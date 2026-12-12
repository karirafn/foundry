using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.Snapshots;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Packet.FeedbackAfterApproval;
using Foundry.Modules.Improvement.Features.Packet.Flow;
using Foundry.Modules.Improvement.Features.Packet.MergedWork;
using Foundry.Modules.Improvement.Features.Packet.ReadyWait;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Packet;

/// <summary>
/// Builds and stores an audit's Metrics Packet from the source modules' Contracts queries over the 30 days before the
/// audit, and recomputes any one entry over another window with the same definition.
/// </summary>
internal sealed class MetricsPacketBuilder(
    IWorkerMetricsQueries workerMetrics,
    IWorkerRunQueries workerRuns,
    IIssueMetricsQueries issueMetrics,
    IWebhookMetricsQueries webhookMetrics,
    IRepositoryDispatchQueries repositoryDispatch,
    IGlobalSettingsQueries settings,
    IOutboxDeadLetterQueries outboxDeadLetters,
    DbContext dbContext)
{
    /// <param name="previousAuditStartedAt">
    /// When the previous audit started; an entry is new when a run or completed issue behind it ended after that.
    /// <see langword="null"/> for the first audit, so no entry is new.
    /// </param>
    public async Task<MetricsPacket> BuildAsync(
        Guid auditId,
        DateTimeOffset? previousAuditStartedAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        DateTimeOffset from = now - ImprovementMetricIds.Window;

        IReadOnlyList<MetricEntry> entries = await ComputeAsync(from, now, cancellationToken);
        IReadOnlyList<MetricEntry> marked = await MarkNewAsync(entries, previousAuditStartedAt, now, cancellationToken);
        IReadOnlyList<MetricEntry> trended = await WithTrendsAsync(marked, now, cancellationToken);

        // Marked before the trim, so a new run or issue beyond the newest ids still marks its entry new.
        MetricsPacket packet = MetricsPacket.Assemble(
            auditId,
            from,
            now,
            [.. trended.Select(e => e.WithNewestIds(MetricsPacket.MaxIdsPerEntry))],
            now);

        dbContext.Set<MetricsPacket>().Add(packet);
        await dbContext.SaveChangesAsync(cancellationToken);

        return packet;
    }

    /// <summary>Computes the entry <paramref name="id"/> over the half-open window [<paramref name="from"/>, <paramref name="to"/>).</summary>
    public async Task<Result<MetricEntry>> RecomputeAsync(
        MetricEntryId id,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<MetricEntry>> window = await RecomputeAsync(from, to, cancellationToken);

        if (window is not Result<IReadOnlyList<MetricEntry>>.Success { Value: { } entries })
        {
            return Result<MetricEntry>.Fail(((Result<IReadOnlyList<MetricEntry>>.Failure)window).Error);
        }

        MetricEntry? entry = entries.FirstOrDefault(e => e.Id == id);

        return entry is null
            ? Result<MetricEntry>.Fail(new Error(
                "Improvement.UnknownMetricEntry",
                $"The window {from:O} to {to:O} produces no metric entry '{id}'."))
            : Result<MetricEntry>.Ok(entry);
    }

    /// <summary>
    /// Computes every entry over the half-open window [<paramref name="from"/>, <paramref name="to"/>) with the same
    /// definitions, so several entries are recomputed with one read of the sources.
    /// </summary>
    public async Task<Result<IReadOnlyList<MetricEntry>>> RecomputeAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        if (to <= from)
        {
            return Result<IReadOnlyList<MetricEntry>>.Fail(new Error(
                "Improvement.InvalidWindow",
                $"A window must end after it starts; got {from:O} to {to:O}."));
        }

        return Result<IReadOnlyList<MetricEntry>>.Ok(await ComputeAsync(from, to, cancellationToken));
    }

    private async Task<IReadOnlyList<MetricEntry>> ComputeAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        WorkerRunMetrics runs = await workerMetrics.GetRunMetricsAsync(from, to, cancellationToken);
        IssueLifecycleMetrics lifecycle = await issueMetrics.GetLifecycleMetricsAsync(from, to, cancellationToken);
        IReadOnlyList<IssueId> completed = await issueMetrics.GetCompletedIssueIdsAsync(from, to, cancellationToken);
        IReadOnlyList<MissedWebhookChangeCount> missed = await webhookMetrics.GetMissedWebhookChangesAsync(
            from,
            to,
            cancellationToken);
        IReadOnlyList<ReadyStay> stays = await issueMetrics.GetReadyStaysAsync(from, to, cancellationToken);
        DispatchPauseHistory pauses = await workerMetrics.GetDispatchPauseIntervalsAsync(from, to, cancellationToken);
        IReadOnlyList<IssueFlowFacts> flow = await issueMetrics.GetFlowFactsAsync(from, to, cancellationToken);
        // Reaches back to the earliest span a flow figure measures, so downtime before the window is left out of it.
        DowntimeHistory downtime = await workerMetrics.GetDowntimeIntervalsAsync(
            EarliestSpanStart(from, flow),
            to,
            cancellationToken);
        SlotSpanHistory slotSpans = await workerMetrics.GetSlotSpansAsync(from, to, cancellationToken);
        int maxConcurrent = await settings.GetMaxConcurrentAsync(cancellationToken);
        IReadOnlyList<RepositoryWaitFacts> repositories = await repositoryDispatch.GetDispatchFactsAsync(
            [.. stays.Select(s => s.MonitoredRepositoryId).Distinct()],
            cancellationToken);
        IReadOnlyList<ReviewApproval> approvals = await workerMetrics.GetReviewApprovalsAsync(from, to, cancellationToken);
        IReadOnlyList<PersonReviewHistory> reviewHistories = await issueMetrics.GetPersonReviewHistoryAsync(
            [.. approvals.Select(a => IssueId.From(a.IssueId)).Distinct()],
            cancellationToken);
        // Reaches back one follow-up period, so every merge whose period ends in the window is read with its fixes.
        IReadOnlyList<MergedIssue> merged = await issueMetrics.GetMergedIssuesAsync(
            from - ImprovementMetricIds.FollowUpPeriod,
            to,
            cancellationToken);
        IReadOnlyList<ReviewedChange> reviewedChanges = await workerMetrics.GetLatestReviewedChangesAsync(
            [.. merged.Select(m => m.IssueId.Value)],
            cancellationToken);
        IReadOnlyList<string> atDefault = await settings.GetSettingsAtDefaultAsync(cancellationToken);
        IReadOnlyList<OutboxDeadLetterCount> deadLetters = await outboxDeadLetters.GetDeadLetterCountsAsync(cancellationToken);
        List<Suggestion> measured = await dbContext.Set<Suggestion>()
            .AsNoTracking()
            .Where(s => s.State == SuggestionState.Measured)
            .ToListAsync(cancellationToken);
        (int helped, int decided, IReadOnlyList<string> trackRecord) = TrackRecord.Count(measured);

        List<MetricEntry> entries =
        [
            .. WorkerEntries(runs),
            .. IssueEntries(lifecycle),
            CostPerCompletedIssue(completed, runs),
            .. MissedWebhookEntries(missed),
            .. ReadyWaitComposer.Compose(to, stays, pauses, downtime, repositories),
            .. FlowComposer.Compose(from, to, flow, downtime),
            SlotUseComposer.Compose(from, to, slotSpans, downtime, maxConcurrent),
            .. FeedbackAfterApprovalComposer.Compose(to, approvals, reviewHistories),
            .. PullRequestSizeComposer.Compose([.. merged.Where(m => m.CompletedAt >= from)], reviewedChanges),
            .. BugFixFollowUpComposer.Compose(from, to, merged, reviewedChanges),
            .. OutboxDeadLetterEntries(deadLetters),
            Entry(
                ImprovementMetricIds.SettingsAtDefault.Id,
                ImprovementMetricIds.SettingsAtDefault.Family,
                atDefault.Count,
                denominator: null,
                items: atDefault),
            Entry(
                TrackRecord.Definition.Id,
                TrackRecord.Definition.Family,
                helped,
                decided,
                noData: trackRecord.Count == 0,
                items: trackRecord),
        ];

        entries.AddRange(EmptyFamilies(entries));

        return entries;
    }

    private static IEnumerable<MetricEntry> WorkerEntries(WorkerRunMetrics runs)
    {
        // Spend per issue is the input to the cost per completed issue, one row per issue with runs: not a figure of
        // its own in the packet.
        foreach (WorkerMetric metric in runs.Metrics.Where(m => m.Id != WorkerMetricIds.SpendByIssue.Id))
        {
            // A keyed repository figure's key already is the repository id, so only an unkeyed one gets it appended.
            yield return Entry(
                metric.RepositoryId is { } repositoryId && metric.Key.Length == 0
                    ? ImprovementMetricIds.ForRepository(metric.Id, repositoryId)
                    : metric.Id,
                new EntryFamily(metric.Family, metric.Key, metric.Template),
                metric.Value,
                metric.Denominator,
                runIds: [.. metric.RunIds.Select(r => r.Value)],
                repositoryId: metric.RepositoryId,
                unknownCount: metric.UnknownCount,
                noData: metric.NoData ? true : null,
                direction: metric.Direction);
        }

        foreach (WorkerNeverUsedTokens neverUsed in runs.NeverUsed)
        {
            yield return Entry(
                neverUsed.Definition.Id,
                new EntryFamily(neverUsed.Definition.Family, neverUsed.Definition.Key, neverUsed.Definition.Template),
                neverUsed.Tokens.Count,
                neverUsed.DeclaredCount,
                items: neverUsed.Tokens);
        }
    }

    private static IEnumerable<MetricEntry> IssueEntries(IssueLifecycleMetrics lifecycle)
    {
        foreach (IssueMetric metric in lifecycle.Metrics)
        {
            yield return Entry(
                metric.RepositoryId is { } repositoryId ? ImprovementMetricIds.ForRepository(metric.Id, repositoryId) : metric.Id,
                new EntryFamily(metric.Family, metric.Key, metric.Template),
                metric.Value,
                metric.Denominator,
                issueIds: [.. metric.IssueIds.Select(i => i.Value)],
                repositoryId: metric.RepositoryId,
                unknownCount: metric.UnknownCount,
                direction: metric.Direction);
        }

        foreach (IssueNeverUsedTokens neverUsed in lifecycle.NeverUsed)
        {
            yield return Entry(
                neverUsed.Definition.Id,
                new EntryFamily(neverUsed.Definition.Family, neverUsed.Definition.Key, neverUsed.Definition.Template),
                neverUsed.Tokens.Count,
                neverUsed.DeclaredCount,
                items: neverUsed.Tokens);
        }
    }

    private static DateTimeOffset EarliestSpanStart(DateTimeOffset from, IReadOnlyList<IssueFlowFacts> flow) =>
        flow.SelectMany(f => f.StartedAt is { } started ? new[] { f.DetectedAt, started } : [f.DetectedAt])
            .Append(from)
            .Min();

    private static MetricEntry CostPerCompletedIssue(IReadOnlyList<IssueId> completed, WorkerRunMetrics runs)
    {
        Dictionary<Guid, WorkerMetric> spendByIssue = runs.Metrics
            .Where(m => m.Id == WorkerMetricIds.SpendByIssue.Id && m.IssueId is not null)
            .ToDictionary(m => m.IssueId!.Value);

        decimal knownCost = 0m;
        int known = 0;

        foreach (IssueId issueId in completed)
        {
            if (spendByIssue.TryGetValue(issueId.Value, out WorkerMetric? spend)
                && spend.Value is { } cost
                && spend.UnknownCount == 0)
            {
                knownCost += cost;
                known++;
            }
        }

        int unknown = completed.Count - known;

        return Entry(
            ImprovementMetricIds.CostPerCompletedIssue.Id,
            ImprovementMetricIds.CostPerCompletedIssue.Family,
            known == 0 && unknown > 0 ? null : knownCost,
            known,
            issueIds: [.. completed.Take(MetricEntry.MaxIssueIds).Select(i => i.Value)],
            unknownCount: unknown,
            noData: completed.Count == 0,
            direction: ImprovementMetricIds.CostPerCompletedIssue.Direction);
    }

    private static IEnumerable<MetricEntry> MissedWebhookEntries(IReadOnlyList<MissedWebhookChangeCount> missed)
    {
        foreach (MissedChangeCategory category in Enum.GetValues<MissedChangeCategory>())
        {
            List<MissedWebhookChangeCount> rows = [.. missed.Where(m => m.Category == category)];
            PacketEntryDefinition total = ImprovementMetricIds.MissedWebhookChanges(category);

            yield return Entry(
                total.Id,
                total.Family,
                rows.Sum(r => r.Count),
                denominator: null,
                noData: rows.Count == 0,
                direction: total.Direction);

            foreach (MissedWebhookChangeCount row in rows)
            {
                PacketEntryDefinition perRepository = ImprovementMetricIds.MissedWebhookChanges(category, row.RepositoryId);
                yield return Entry(
                    perRepository.Id,
                    perRepository.Family,
                    row.Count,
                    denominator: null,
                    repositoryId: row.RepositoryId,
                    direction: perRepository.Direction);
            }
        }
    }

    private static IEnumerable<MetricEntry> OutboxDeadLetterEntries(IReadOnlyList<OutboxDeadLetterCount> deadLetters)
    {
        PacketEntryDefinition total = ImprovementMetricIds.OutboxDeadLetters;

        yield return Entry(
            total.Id,
            total.Family,
            deadLetters.Sum(d => d.Count),
            denominator: null,
            direction: total.Direction);

        // A dead letter's type may no longer resolve, so its name is read from the stored text, not from Type.GetType.
        ILookup<string, OutboxDeadLetterCount> byShortName = deadLetters
            .Where(d => d.Count > 0)
            .ToLookup(d => ShortTypeName(d.EventType), StringComparer.Ordinal);

        // The query returns each full type name once, so a short name shared by several rows spans namespaces.
        foreach (IGrouping<string, OutboxDeadLetterCount> sameShortName in byShortName)
        {
            bool shared = sameShortName.Count() > 1;

            foreach (OutboxDeadLetterCount type in sameShortName)
            {
                PacketEntryDefinition byType = ImprovementMetricIds.OutboxDeadLettersByType(shared ? type.EventType : sameShortName.Key);
                yield return Entry(byType.Id, byType.Family, type.Count, denominator: null, direction: byType.Direction);
            }
        }
    }

    private static string ShortTypeName(string fullName)
    {
        int lastDot = fullName.LastIndexOf('.');
        return lastDot < 0 ? fullName : fullName[(lastDot + 1)..];
    }

    private static IEnumerable<MetricEntry> EmptyFamilies(IReadOnlyList<MetricEntry> entries)
    {
        foreach (SourceFamily family in ImprovementMetricIds.GroupedFamilies.Where(f => !f.HasTotal))
        {
            if (entries.Any(e => e.Id.Value.StartsWith(family.Prefix + ".", StringComparison.Ordinal)))
            {
                continue;
            }

            PacketEntryDefinition definition = ImprovementMetricIds.EmptyFamily(family);
            yield return Entry(definition.Id, definition.Family, 0, 0, noData: true);
        }
    }

    /// <summary>
    /// Gives each entry the <see cref="TrendRule"/> trend of its latest finished week's snapshot against up to
    /// <see cref="TrendRule.WindowWeeks"/> finished weeks before it, reading only weeks stored under the entry's current
    /// definition with a value.
    /// </summary>
    private async Task<IReadOnlyList<MetricEntry>> WithTrendsAsync(
        IReadOnlyList<MetricEntry> entries,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        DateTimeOffset latest = SnapshotBucket.Containing(BucketKind.Week, now).Start.AddDays(-7);
        DateTimeOffset earliest = latest.AddDays(-7 * TrendRule.WindowWeeks);

        List<MetricSnapshot> weeks = await dbContext.Set<MetricSnapshot>()
            .AsNoTracking()
            .Where(s => s.BucketKind == BucketKind.Week
                && s.BucketStart >= earliest
                && s.BucketStart <= latest
                && !s.NoData
                && s.Value != null)
            .ToListAsync(cancellationToken);
        ILookup<string, MetricSnapshot> byEntry = weeks.ToLookup(s => s.EntryId, StringComparer.Ordinal);

        return [.. entries.Select(e => e.WithTrend(TrendOf(e, byEntry[e.Id.Value], latest)))];
    }

    private static MetricTrend? TrendOf(MetricEntry entry, IEnumerable<MetricSnapshot> weeks, DateTimeOffset latest)
    {
        if (entry.NoData)
        {
            return null;
        }

        List<MetricSnapshot> sameDefinition =
            [.. weeks.Where(w => string.Equals(w.Definition, entry.Definition, StringComparison.Ordinal))];

        if (sameDefinition.FirstOrDefault(w => w.BucketStart == latest) is not { Value: { } value } current)
        {
            return null;
        }

        return TrendRule.Of(
            [.. sameDefinition.Where(w => w.BucketStart < latest).Select(w => w.Value).OfType<decimal>()],
            value,
            current.Denominator,
            entry.Direction);
    }

    private async Task<IReadOnlyList<MetricEntry>> MarkNewAsync(
        IReadOnlyList<MetricEntry> entries,
        DateTimeOffset? previousAuditStartedAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (previousAuditStartedAt is not { } previous || previous >= now)
        {
            return entries;
        }

        List<Guid> runIds = [.. entries.SelectMany(e => e.RunIds).Distinct()];
        IReadOnlyDictionary<Guid, DateTimeOffset> endTimes = runIds.Count == 0
            ? new Dictionary<Guid, DateTimeOffset>()
            : await workerRuns.GetRunEndTimesAsync(runIds, cancellationToken);
        HashSet<Guid> newRuns = [.. endTimes.Where(e => e.Value > previous).Select(e => e.Key)];

        IReadOnlyList<IssueId> completedSince = await issueMetrics.GetCompletedIssueIdsAsync(previous, now, cancellationToken);
        HashSet<Guid> newIssues = [.. completedSince.Select(i => i.Value)];

        return
        [
            .. entries.Select(e => e.RunIds.Any(newRuns.Contains) || e.IssueIds.Any(newIssues.Contains) ? e.MarkedNew() : e),
        ];
    }

    internal static MetricEntry Entry(
        string id,
        EntryFamily family,
        decimal? value,
        decimal? denominator,
        IReadOnlyList<Guid>? runIds = null,
        IReadOnlyList<Guid>? issueIds = null,
        MonitoredRepositoryId? repositoryId = null,
        int? unknownCount = null,
        bool? noData = null,
        IReadOnlyList<string>? items = null,
        MetricDirection direction = MetricDirection.None)
    {
        Result<MetricEntry> created = MetricEntryId.Create(id).Match(
            onSuccess: entryId => MetricEntry.Create(
                entryId,
                family.Render(),
                value,
                denominator,
                runIds ?? [],
                repositoryId,
                issueIds,
                unknownCount,
                noData ?? denominator == 0,
                items,
                direction: direction,
                family: family),
            onFailure: Result<MetricEntry>.Fail);

        // A source caps its ids at the same 20 and always names its figures, so a failure here is a defect in code.
        return created.Match(
            onSuccess: entry => entry,
            onFailure: error => throw new InvalidOperationException($"Metric entry '{id}' is invalid: {error.Message}"));
    }
}
