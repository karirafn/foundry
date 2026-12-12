using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.Snapshots;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Packet;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Features;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared.Infrastructure.Outbox;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Settings.Features;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

/// <summary>
/// Runs the builder over an in-memory database (packet storage and the real Settings query) with the Workers, Issues and
/// Monitoring Contracts queries answering what each test sets.
/// </summary>
public abstract class MetricsPacketBuilderFixture : IAsyncDisposable
{
    protected static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    protected static readonly DateTimeOffset WindowStart = Now.AddDays(-30);

    private readonly SqliteConnection _connection;

    protected MetricsPacketBuilderFixture()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();
    }

    protected StubWorkerMetrics Workers { get; } = new();

    protected StubWorkerRunQueries Runs { get; } = new();

    protected StubIssueMetrics Issues { get; } = new();

    protected StubWebhookMetrics Webhooks { get; } = new();

    protected StubRepositoryDispatchQueries Repositories { get; } = new(info: null);

    protected StubOutboxDeadLetterQueries DeadLetters { get; } = new();

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    protected FoundryDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);

    private protected async Task<MetricsPacket> BuildAsync(Guid? auditId = null, DateTimeOffset? previousAuditStartedAt = null, DateTimeOffset? now = null)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        return await Builder(dbContext).BuildAsync(auditId ?? Guid.NewGuid(), previousAuditStartedAt, now ?? Now, Ct);
    }

    private protected async Task<Foundry.Shared.Result<MetricEntry>> RecomputeAsync(string id, DateTimeOffset from, DateTimeOffset to)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        MetricEntryId entryId = MetricEntryId.Create(id).ShouldBeOfType<Foundry.Shared.Result<MetricEntryId>.Success>().Value;
        return await Builder(dbContext).RecomputeAsync(entryId, from, to, Ct);
    }

    /// <summary>
    /// Stores the snapshot of the ISO week starting <paramref name="weekStart"/>, recomputed from the sources as set now,
    /// as the snapshot filler stores it.
    /// </summary>
    private protected async Task StoreWeekSnapshotAsync(DateTimeOffset weekStart)
    {
        SnapshotBucket bucket = SnapshotBucket.Containing(BucketKind.Week, weekStart);

        await using FoundryDbContext db = CreateDbContext();
        IReadOnlyList<MetricEntry> entries = (await Builder(db).RecomputeAsync(bucket.Start, bucket.End, Ct))
            .ShouldBeOfType<Foundry.Shared.Result<IReadOnlyList<MetricEntry>>.Success>().Value;
        db.Set<MetricSnapshot>().AddRange(entries.Select(e => MetricSnapshot.Computed(bucket, e)));
        await db.SaveChangesAsync(Ct);
    }

    private protected static MetricEntry Entry(MetricsPacket packet, string id) => packet.Entries.Single(e => e.Id.Value == id);

    private protected MetricsPacketBuilder Builder(FoundryDbContext dbContext) =>
        new(
            Workers,
            Runs,
            Issues,
            Webhooks,
            Repositories,
            new GlobalSettingsQueries(dbContext, new StubWebhookIngressProbe(), new NullDispatchPauseQueries(), MonitoredRepositoryChecks.Over(dbContext)),
            DeadLetters,
            dbContext);

    protected sealed class StubWorkerMetrics : IWorkerMetricsQueries
    {
        public List<WorkerMetric> Metrics { get; } = [];

        public List<WorkerNeverUsedTokens> NeverUsed { get; } = [];

        public List<(DateTimeOffset From, DateTimeOffset To)> Windows { get; } = [];

        public List<PauseInterval> PauseIntervals { get; } = [];

        public DateTimeOffset IntervalsRecordedSince { get; set; } = DateTimeOffset.MinValue;

        public Task<WorkerRunMetrics> GetRunMetricsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
        {
            Windows.Add((from, to));
            return Task.FromResult(new WorkerRunMetrics(from, to, [.. Metrics], [.. NeverUsed]));
        }

        public Task<DispatchPauseHistory> GetDispatchPauseIntervalsAsync(
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken) =>
            Task.FromResult(new DispatchPauseHistory(
                IntervalsRecordedSince,
                [.. PauseIntervals.Where(i => i.StartedAt < to && (i.EndedAt ?? to) > from)]));

        public List<ReviewApproval> Approvals { get; } = [];

        /// <summary>When Host Sessions began; every window is running time unless a test says otherwise.</summary>
        public DateTimeOffset SessionsRecordedSince { get; set; } = DateTimeOffset.MinValue;

        public List<DowntimeInterval> Downtime { get; } = [];

        public List<(DateTimeOffset From, DateTimeOffset To)> DowntimeWindows { get; } = [];

        public Task<DowntimeHistory> GetDowntimeIntervalsAsync(
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken)
        {
            DowntimeWindows.Add((from, to));
            return Task.FromResult(new DowntimeHistory(
                SessionsRecordedSince,
                [
                    .. Downtime
                        .Where(d => d.StartedAt < to && d.EndedAt > from)
                        .Select(d => new DowntimeInterval(d.StartedAt > from ? d.StartedAt : from, d.EndedAt < to ? d.EndedAt : to)),
                ]));
        }

        public List<SlotSpan> SlotSpans { get; } = [];

        public int MissingExitCount { get; set; }

        public Task<SlotSpanHistory> GetSlotSpansAsync(
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken) =>
            Task.FromResult(new SlotSpanHistory(
                [.. SlotSpans.Where(s => s.CreatedAt < to && s.ExitedAt > from).OrderByDescending(s => s.ExitedAt)],
                MissingExitCount));

        public Task<IReadOnlyList<ReviewApproval>> GetReviewApprovalsAsync(
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReviewApproval>>([.. Approvals.Where(a => a.CompletedAt >= from && a.CompletedAt < to)]);

        public List<ReviewedChange> ReviewedChanges { get; } = [];

        public Task<IReadOnlyList<ReviewedChange>> GetLatestReviewedChangesAsync(
            IReadOnlyCollection<Guid> issueIds,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReviewedChange>>([.. ReviewedChanges.Where(c => issueIds.Contains(c.IssueId))]);

        public DateTimeOffset? FirstRunCreatedAt { get; set; }

        public Task<DateTimeOffset?> GetFirstRunCreatedAtAsync(CancellationToken cancellationToken) =>
            Task.FromResult(FirstRunCreatedAt);

        public Task<IReadOnlyList<FrictionNote>> GetFrictionNotesAsync(
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException("The packet reads no friction notes.");
    }

    protected sealed class StubIssueMetrics : IIssueMetricsQueries
    {
        public List<IssueMetric> Metrics { get; } = [];

        public List<IssueNeverUsedTokens> NeverUsed { get; } = [];

        /// <summary>Completed issues with the time each entered completed.</summary>
        public List<(IssueId Id, DateTimeOffset CompletedAt)> Completed { get; } = [];

        public Task<IssueLifecycleMetrics> GetLifecycleMetricsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            Task.FromResult(new IssueLifecycleMetrics(from, to, [.. Metrics], [.. NeverUsed]));

        public Task<IReadOnlyList<IssueId>> GetCompletedIssueIdsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IssueId>>(
            [
                .. Completed
                    .Where(c => c.CompletedAt >= from && c.CompletedAt < to)
                    .OrderByDescending(c => c.CompletedAt)
                    .Select(c => c.Id),
            ]);

        public Task<int> CountFinishedIssuesAsync(DateTimeOffset? since, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The packet builder counts no finished issues.");

        public DateTimeOffset? FirstTransitionAt { get; set; }

        public Task<DateTimeOffset?> GetFirstTransitionAtAsync(CancellationToken cancellationToken) =>
            Task.FromResult(FirstTransitionAt);

        public List<ReadyStay> Stays { get; } = [];

        public Task<IReadOnlyList<ReadyStay>> GetReadyStaysAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReadyStay>>([.. Stays.Where(s => s.StartedAt >= from && s.ClaimedAt < to)]);

        public List<PersonReviewHistory> ReviewHistories { get; } = [];

        public Task<IReadOnlyList<PersonReviewHistory>> GetPersonReviewHistoryAsync(
            IReadOnlyCollection<IssueId> issueIds,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PersonReviewHistory>>([.. ReviewHistories.Where(h => issueIds.Contains(h.IssueId))]);

        public List<MergedIssue> Merged { get; } = [];

        public Task<IReadOnlyList<MergedIssue>> GetMergedIssuesAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MergedIssue>>(
                [.. Merged.Where(m => m.CompletedAt >= from && m.CompletedAt < to).OrderByDescending(m => m.CompletedAt)]);

        public List<IssueFlowFacts> Flow { get; } = [];

        public Task<IReadOnlyList<IssueFlowFacts>> GetFlowFactsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IssueFlowFacts>>(
            [
                .. Flow.Where(f => (f.StartedAt is { } started && started >= from && started < to)
                    || (f.Completion is { } completion && completion.CompletedAt >= from && completion.CompletedAt < to)),
            ]);
    }

    protected sealed class StubWebhookMetrics : IWebhookMetricsQueries
    {
        public List<MissedWebhookChangeCount> Counts { get; } = [];

        public Task<IReadOnlyList<MissedWebhookChangeCount>> GetMissedWebhookChangesAsync(
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MissedWebhookChangeCount>>([.. Counts]);
    }

    protected sealed class StubOutboxDeadLetterQueries : IOutboxDeadLetterQueries
    {
        public List<OutboxDeadLetterCount> Counts { get; } = [];

        public Task<IReadOnlyList<OutboxDeadLetterCount>> GetDeadLetterCountsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<OutboxDeadLetterCount>>([.. Counts]);
    }
}
