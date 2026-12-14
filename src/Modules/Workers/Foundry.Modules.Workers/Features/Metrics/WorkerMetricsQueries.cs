using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.DispatchPauses;
using Foundry.Modules.Workers.Features.Verdicts;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Workers.Features.Metrics;

/// <summary>
/// Computes the run figures from the terminal runs of the window: a completed run by its completion time and a failed
/// run by its failure time. Runs still in flight or awaiting publication are left out. A figure whose field a run did not
/// record counts that run as unknown, never as zero.
/// </summary>
internal sealed class WorkerMetricsQueries(DbContext db) : IWorkerMetricsQueries
{
    private static readonly (RunVerdictStatus? Status, string Token)[] VerdictStates =
    [
        (RunVerdictStatus.Done, "done"),
        (RunVerdictStatus.NeedsInput, "needs_input"),
        (RunVerdictStatus.Missing, "missing"),
        (RunVerdictStatus.Invalid, "invalid"),
        (null, WorkerMetricIds.NoVerdictKey),
    ];

    private static readonly (ReviewVerdictOutcome Outcome, string Token)[] ReviewOutcomes =
    [
        (ReviewVerdictOutcome.Approved, "approved"),
        (ReviewVerdictOutcome.ApprovedForPerson, "approved_for_person"),
        (ReviewVerdictOutcome.ChangesRequested, "changes_requested"),
    ];

    private static readonly (WorkerTokenKind Kind, Func<RunRow, decimal?> Read)[] TokenBuckets =
    [
        (WorkerTokenKind.Input, row => row.InputTokens),
        (WorkerTokenKind.CacheRead, row => row.CacheReadInputTokens),
        (WorkerTokenKind.CacheCreation, row => row.CacheCreationInputTokens),
        (WorkerTokenKind.Output, row => row.OutputTokens),
    ];

    private static readonly (PauseIntervalReason Reason, string Token)[] PauseReasons =
    [
        (PauseIntervalReason.Operator, "operator"),
        (PauseIntervalReason.UsageLimit, "usage_limit"),
        (PauseIntervalReason.Host, "host"),
        (PauseIntervalReason.PackageProxy, "package_proxy"),
    ];

    private static readonly (WorkerRunDimension Dimension, Func<RunRow, string> Key)[] Dimensions =
    [
        (WorkerRunDimension.Role, row => row.Role.Name),
        (WorkerRunDimension.Demand, row => row.Demand switch
        {
            ImplementDemand.Routine => "routine",
            ImplementDemand.Demanding => "demanding",
            _ => row.Role == WorkerRole.Implement ? WorkerMetricIds.UnknownKey : WorkerMetricIds.NoDemandKey,
        }),
        (WorkerRunDimension.Model, row => row.Model switch
        {
            null => WorkerMetricIds.UnknownKey,
            "" => WorkerMetricIds.DefaultModelKey,
            string model => model,
        }),
        (WorkerRunDimension.Kind, row => row.Kind?.Name
            ?? (row.Role.ClaimsIssue ? WorkerMetricIds.UnknownKey : WorkerMetricIds.NoKindKey)),
    ];

    public async Task<WorkerRunMetrics> GetRunMetricsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        if (to <= from)
        {
            throw new ArgumentException($"The window must end after it starts; it runs from {from:O} to {to:O}.", nameof(to));
        }

        List<RunRow> rows = await RowsInWindowAsync(from, to, cancellationToken);
        List<RaisedReason> reasonsEver = await db.Set<FailedRun>()
            .AsNoTracking()
            .Select(run => new RaisedReason(run.FailedAt, run.Reason))
            .ToListAsync(cancellationToken);

        List<WorkerMetric> metrics =
        [
            .. Failures(rows),
            FailureRate(rows),
            .. Verdicts(rows),
            .. Spend(rows),
            .. CostByRepository(rows),
            .. SpendByIssue(rows),
            .. CostUnavailable(rows),
            .. ToolErrors(rows),
            .. Friction(rows),
            .. ReviewFindings(rows),
            .. LanguageLoadCounts(rows),
            .. Phases(rows, to),
            .. PrepareTimes(rows),
            .. DependencyScanTimes(rows),
            .. await DispatchPausedHoursAsync(from, to, cancellationToken),
        ];

        WorkerNeverUsedTokens[] neverUsed =
        [
            NeverRaised(
                WorkerMetricIds.NeverUsedFailureCategoriesEver,
                reasonsEver.Select(raised => raised.Reason.CategoryToken)),
            RaisedOnlyBeforeWindow(
                reasonsEver.Where(raised => raised.FailedAt < from).Select(raised => raised.Reason.CategoryToken),
                rows.Where(row => row.Reason is not null).Select(row => row.Reason!.CategoryToken)),
        ];

        return new WorkerRunMetrics(from, to, metrics, neverUsed);
    }

    public async Task<IReadOnlyList<FrictionNote>> GetFrictionNotesAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        if (to <= from)
        {
            throw new ArgumentException($"The window must end after it starts; it runs from {from:O} to {to:O}.", nameof(to));
        }

        List<RunRow> rows = await RowsInWindowAsync(from, to, cancellationToken);
        return
        [
            .. rows.SelectMany(row => (row.Friction ?? []).Select(item => new FrictionNote(
                row.Id,
                row.Role.Name,
                row.IssueId?.Value,
                row.PreparedRepositoryId,
                FrictionCategoryTokens.ToToken(item.Category),
                item.Note,
                row.EndedAt))),
        ];
    }

    public async Task<DispatchPauseHistory> GetDispatchPauseIntervalsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        if (to <= from)
        {
            throw new ArgumentException($"The window must end after it starts; it runs from {from:O} to {to:O}.", nameof(to));
        }

        // With no row nothing was ever recorded, so recording has not begun and no time is known.
        if (await db.FindDispatchPauseNoTrackingAsync(cancellationToken) is not { } pause)
        {
            return new DispatchPauseHistory(DateTimeOffset.MaxValue, []);
        }

        List<DispatchPauseInterval> intervals = await db.Set<DispatchPauseInterval>()
            .AsNoTracking()
            .Where(i => i.StartedAt < to && (i.EndedAt == null || i.EndedAt > from))
            .ToListAsync(cancellationToken);

        return new DispatchPauseHistory(
            pause.IntervalsRecordedSince,
            [
                .. intervals
                    .OrderBy(i => i.StartedAt)
                    .Select(i => new PauseInterval(ToContract(i.Reason), i.Host, i.StartedAt, i.EndedAt)),
            ]);
    }

    public async Task<DowntimeHistory> GetDowntimeIntervalsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        if (to <= from)
        {
            throw new ArgumentException($"The window must end after it starts; it runs from {from:O} to {to:O}.", nameof(to));
        }

        // Every session is read: the table gains about two rows a day, and a session that started long before the
        // window may still be merged into the stretch that ends inside it.
        List<HostSession> sessions = await db.Set<HostSession>().AsNoTracking().ToListAsync(cancellationToken);

        if (sessions.Count == 0)
        {
            return new DowntimeHistory(DateTimeOffset.MaxValue, []);
        }

        List<HostSession> ordered = [.. sessions.OrderBy(s => s.StartedAt)];
        List<DowntimeInterval> intervals = [];
        DateTimeOffset mergedEnd = ordered[0].LastSeenAt;

        foreach (HostSession next in ordered.Skip(1))
        {
            DateTimeOffset gapStart = mergedEnd > from ? mergedEnd : from;
            DateTimeOffset gapEnd = next.StartedAt < to ? next.StartedAt : to;

            if (gapStart < gapEnd)
            {
                intervals.Add(new DowntimeInterval(gapStart, gapEnd));
            }

            if (next.LastSeenAt > mergedEnd)
            {
                mergedEnd = next.LastSeenAt;
            }
        }

        return new DowntimeHistory(ordered[0].StartedAt, intervals);
    }

    public async Task<DateTimeOffset?> GetFirstRunCreatedAtAsync(CancellationToken cancellationToken)
    {
        // SQLite cannot order a DateTimeOffset column, so the creation times are compared here.
        List<DateTimeOffset> created = await db.Set<WorkerRun>()
            .AsNoTracking()
            .Select(r => r.CreatedAt)
            .ToListAsync(cancellationToken);

        return created.Count == 0 ? null : created.Min();
    }

    public async Task<SlotSpanHistory> GetSlotSpansAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        if (to <= from)
        {
            throw new ArgumentException($"The window must end after it starts; it runs from {from:O} to {to:O}.", nameof(to));
        }

        // The SQLite provider cannot translate a DateTimeOffset comparison, so the times are read and the window applied
        // after the read. A run awaiting or retrying publication has stopped its container too.
        List<SpanRow> rows =
        [
            .. await db.Set<CompletedRun>()
                .AsNoTracking()
                .Select(run => new SpanRow(run.Id, run.Role, run.CreatedAt, run.ExitedAt, run.CompletedAt))
                .ToListAsync(cancellationToken),
            .. await db.Set<FailedRun>()
                .AsNoTracking()
                .Select(run => new SpanRow(run.Id, run.Role, run.CreatedAt, run.ExitedAt, run.FailedAt))
                .ToListAsync(cancellationToken),
            .. await db.Set<UnpublishedRun>()
                .AsNoTracking()
                .Select(run => new SpanRow(run.Id, run.Role, run.CreatedAt, run.ExitedAt, null))
                .ToListAsync(cancellationToken),
        ];

        List<SlotSpan> spans =
        [
            .. rows
                .Where(row => row.ExitedAt is { } exited && row.CreatedAt < to && exited > from)
                .OrderByDescending(row => row.ExitedAt)
                .Select(row => new SlotSpan(row.Id.Value, row.CreatedAt, row.ExitedAt!.Value)),
        ];

        List<SpanRow> missingExit =
            [.. rows.Where(row => row.ExitedAt is null && row.EndedAt is { } ended && InWindow(ended, from, to))];
        List<WorkerRunId> missingReviewIds = [.. missingExit.Where(row => row.Role == WorkerRole.Review).Select(row => row.Id)];
        HashSet<WorkerRunId> carried = missingReviewIds.Count == 0
            ? []
            :
            [
                .. (await db.Set<CompletedRun>()
                        .AsNoTracking()
                        .Where(run => missingReviewIds.Contains(run.Id) && run.ReviewVerdict != null)
                        .Select(run => new { run.Id, run.ReviewVerdict })
                        .ToListAsync(cancellationToken))
                    .Where(run => run.ReviewVerdict!.CarriedFrom is not null)
                    .Select(run => run.Id),
            ];

        return new SlotSpanHistory(spans, missingExit.Count(row => !carried.Contains(row.Id)));
    }

    public async Task<IReadOnlyList<ReviewApproval>> GetReviewApprovalsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        if (to <= from)
        {
            throw new ArgumentException($"The window must end after it starts; it runs from {from:O} to {to:O}.", nameof(to));
        }

        // The SQLite provider cannot translate a DateTimeOffset comparison, so the review times are read first and only
        // the verdicts of the issues with a review in the window are read in full.
        List<ReviewTime> times = await db.Set<CompletedRun>()
            .AsNoTracking()
            .Where(run => run.IssueId != null && run.ReviewVerdict != null)
            .Select(run => new ReviewTime(run.Id, run.IssueId!.Value, run.CompletedAt))
            .ToListAsync(cancellationToken);

        List<IssueId?> issueIds =
            [.. times.Where(run => InWindow(run.CompletedAt, from, to)).Select(run => (IssueId?)run.IssueId).Distinct()];
        if (issueIds.Count == 0)
        {
            return [];
        }

        Dictionary<WorkerRunId, RecordedReviewVerdict> verdicts = (await db.Set<CompletedRun>()
                .AsNoTracking()
                .Where(run => issueIds.Contains(run.IssueId) && run.ReviewVerdict != null)
                .Select(run => new { run.Id, run.ReviewVerdict })
                .ToListAsync(cancellationToken))
            .ToDictionary(run => run.Id, run => run.ReviewVerdict!);

        List<ReviewApproval> approvals = [];
        foreach (IGrouping<IssueId, ReviewTime> issue in times
            .Where(run => verdicts.TryGetValue(run.Id, out RecordedReviewVerdict? verdict) && verdict.CarriedFrom is null)
            .GroupBy(run => run.IssueId))
        {
            List<ReviewTime> reviews = [.. issue.OrderBy(run => run.CompletedAt)];
            for (int i = 0; i < reviews.Count; i++)
            {
                ReviewTime review = reviews[i];
                if (!InWindow(review.CompletedAt, from, to)
                    || verdicts[review.Id].Outcome is not (ReviewVerdictOutcome.Approved or ReviewVerdictOutcome.ApprovedForPerson))
                {
                    continue;
                }

                DateTimeOffset? next = reviews.Skip(i + 1).Select(later => (DateTimeOffset?)later.CompletedAt).FirstOrDefault();
                approvals.Add(new ReviewApproval(issue.Key.Value, review.Id, review.CompletedAt, verdicts[review.Id].Outcome, next));
            }
        }

        return [.. approvals.OrderBy(approval => approval.CompletedAt)];
    }

    public async Task<IReadOnlyList<ReviewedChange>> GetLatestReviewedChangesAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken)
    {
        if (issueIds.Count == 0)
        {
            return [];
        }

        List<IssueId?> ids = [.. issueIds.Distinct().Select(id => (IssueId?)IssueId.From(id))];

        // The SQLite provider cannot order by a DateTimeOffset, so the completion times are read first and only the
        // latest review's facts per issue are read in full.
        List<ReviewTime> reviews = await db.Set<CompletedRun>()
            .AsNoTracking()
            .Where(run => ids.Contains(run.IssueId) && run.SuppliedReviewFacts != null)
            .Select(run => new ReviewTime(run.Id, run.IssueId!.Value, run.CompletedAt))
            .ToListAsync(cancellationToken);

        List<ReviewTime> latest =
        [
            .. reviews.GroupBy(run => run.IssueId).Select(issue => issue.MaxBy(run => run.CompletedAt)!),
        ];
        List<WorkerRunId> latestIds = [.. latest.Select(run => run.Id)];
        Dictionary<WorkerRunId, SuppliedReviewFacts> facts = (await db.Set<CompletedRun>()
                .AsNoTracking()
                .Where(run => latestIds.Contains(run.Id))
                .Select(run => new { run.Id, run.SuppliedReviewFacts })
                .ToListAsync(cancellationToken))
            .ToDictionary(run => run.Id, run => run.SuppliedReviewFacts!);

        return
        [
            .. latest
                .OrderBy(run => run.CompletedAt)
                .Select(run => ToReviewedChange(run, facts[run.Id])),
        ];
    }

    private static ReviewedChange ToReviewedChange(ReviewTime review, SuppliedReviewFacts facts)
    {
        Dictionary<string, ChangedFileClass> classByPath = new(StringComparer.Ordinal);
        foreach (ClassifiedPath path in facts.ClassifiedPaths)
        {
            classByPath.TryAdd(path.Path.Path, path.Class);
        }

        return new ReviewedChange(
            review.IssueId.Value,
            review.Id,
            review.CompletedAt,
            [.. facts.ClassifiedPaths.Select(path => new ReviewedPath(path.Path.Path, ToContract(path.Path.Status), ToContract(path.Class)))],
            [
                .. facts.AddedLines.Select(range => new ReviewedLineRange(
                    range.Path,
                    range.Start,
                    range.End,
                    ToContract(classByPath.TryGetValue(range.Path, out ChangedFileClass known)
                        ? known
                        : ChangedFileClassifier.Classify(range.Path)))),
            ]);
    }

    private static ReviewedPathStatus ToContract(ChangeStatus status) => status switch
    {
        ChangeStatus.Added => ReviewedPathStatus.Added,
        ChangeStatus.Modified => ReviewedPathStatus.Modified,
        ChangeStatus.Deleted => ReviewedPathStatus.Deleted,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown change status."),
    };

    private static ReviewedPathClass ToContract(ChangedFileClass fileClass) => fileClass switch
    {
        ChangedFileClass.Production => ReviewedPathClass.Production,
        ChangedFileClass.Test => ReviewedPathClass.Test,
        ChangedFileClass.Other => ReviewedPathClass.Other,
        _ => throw new ArgumentOutOfRangeException(nameof(fileClass), fileClass, "Unknown changed file class."),
    };

    private static PauseIntervalReason ToContract(DispatchPauseReason reason) => reason switch
    {
        DispatchPauseReason.Operator => PauseIntervalReason.Operator,
        DispatchPauseReason.UsageLimit => PauseIntervalReason.UsageLimit,
        DispatchPauseReason.Host => PauseIntervalReason.Host,
        DispatchPauseReason.PackageProxy => PauseIntervalReason.PackageProxy,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown dispatch pause reason."),
    };

    /// <summary>The window's terminal runs, newest first.</summary>
    private async Task<List<RunRow>> RowsInWindowAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        // The SQLite provider cannot translate a DateTimeOffset comparison, so the window is applied to the terminal
        // times alone and only the window's runs are read in full.
        List<RunTime> completedTimes = await db.Set<CompletedRun>()
            .AsNoTracking()
            .Select(run => new RunTime(run.Id, run.CompletedAt))
            .ToListAsync(cancellationToken);
        List<RunTime> failedTimes = await db.Set<FailedRun>()
            .AsNoTracking()
            .Select(run => new RunTime(run.Id, run.FailedAt))
            .ToListAsync(cancellationToken);

        List<WorkerRunId> completedIds = [.. completedTimes.Where(run => InWindow(run.EndedAt, from, to)).Select(run => run.Id)];
        List<WorkerRunId> failedIds = [.. failedTimes.Where(run => InWindow(run.EndedAt, from, to)).Select(run => run.Id)];

        List<RunRow> completed = completedIds.Count == 0
            ? []
            : await db.Set<CompletedRun>()
                .AsNoTracking()
                .Where(run => completedIds.Contains(run.Id))
                .Select(run => new RunRow(
                    run.Id,
                    run.IssueId,
                    run.Role,
                    run.CompletedAt,
                    null,
                    run.VerdictStatus,
                    run.Demand,
                    run.Model,
                    run.Kind,
                    run.ResultSummary != null ? run.ResultSummary.InputTokens : null,
                    run.ResultSummary != null ? run.ResultSummary.CacheReadInputTokens : null,
                    run.ResultSummary != null ? run.ResultSummary.CacheCreationInputTokens : null,
                    run.ResultSummary != null ? run.ResultSummary.OutputTokens : null,
                    run.ResultSummary != null ? run.ResultSummary.TotalCostUsd : null,
                    run.ResultSummary != null ? (int?)run.ResultSummary.NumTurns : null,
                    run.ToolErrors,
                    run.Friction,
                    run.ReviewVerdict,
                    run.LanguageRulesLoaded,
                    run.LanguageSkillsLoaded,
                    run.LanguageRulesFailed,
                    run.CreatedAt,
                    run.StartAttemptedAt,
                    run.StartedAt,
                    run.ExitedAt,
                    run.PublishedAt,
                    run.PrepareMs,
                    run.DependencyScanMs,
                    run.PreparedRepositoryId))
                .ToListAsync(cancellationToken);

        List<RunRow> failed = failedIds.Count == 0
            ? []
            : await db.Set<FailedRun>()
                .AsNoTracking()
                .Where(run => failedIds.Contains(run.Id))
                .Select(run => new RunRow(
                    run.Id,
                    run.IssueId,
                    run.Role,
                    run.FailedAt,
                    run.Reason,
                    run.VerdictStatus,
                    run.Demand,
                    run.Model,
                    run.Kind,
                    run.ResultSummary != null ? run.ResultSummary.InputTokens : null,
                    run.ResultSummary != null ? run.ResultSummary.CacheReadInputTokens : null,
                    run.ResultSummary != null ? run.ResultSummary.CacheCreationInputTokens : null,
                    run.ResultSummary != null ? run.ResultSummary.OutputTokens : null,
                    run.ResultSummary != null ? run.ResultSummary.TotalCostUsd : null,
                    run.ResultSummary != null ? (int?)run.ResultSummary.NumTurns : null,
                    run.ToolErrors,
                    run.Friction,
                    run.ReviewVerdict,
                    run.LanguageRulesLoaded,
                    run.LanguageSkillsLoaded,
                    run.LanguageRulesFailed,
                    run.CreatedAt,
                    run.StartAttemptedAt,
                    run.StartedAt,
                    run.ExitedAt,
                    run.PublishedAt,
                    run.PrepareMs,
                    run.DependencyScanMs,
                    run.PreparedRepositoryId))
                .ToListAsync(cancellationToken);

        return [.. completed.Concat(failed).OrderByDescending(row => row.EndedAt)];
    }

    private static bool InWindow(DateTimeOffset at, DateTimeOffset from, DateTimeOffset to) => at >= from && at < to;

    private static IEnumerable<IGrouping<string, RunRow>> ByRole(IReadOnlyList<RunRow> rows) =>
        rows.GroupBy(row => row.Role.Name).OrderBy(group => group.Key, StringComparer.Ordinal);

    private static IEnumerable<WorkerMetric> Failures(IReadOnlyList<RunRow> rows)
    {
        foreach (IGrouping<string, RunRow> role in ByRole(rows))
        {
            int roleRuns = role.Count();
            IEnumerable<IGrouping<string, RunRow>> categories = role
                .Where(row => row.Reason is not null)
                .GroupBy(row => row.Reason!.CategoryToken)
                .OrderBy(group => group.Key, StringComparer.Ordinal);

            foreach (IGrouping<string, RunRow> category in categories)
            {
                yield return new WorkerMetric(
                    WorkerMetricIds.Failures(role.Key, category.Key),
                    category.Count(),
                    roleRuns,
                    RunIds(category));
            }
        }
    }

    private static WorkerMetric FailureRate(IReadOnlyList<RunRow> rows)
    {
        List<RunRow> failed = [.. rows.Where(row => row.Reason is not null)];
        return new WorkerMetric(WorkerMetricIds.FailureRate, failed.Count, rows.Count, RunIds(failed));
    }

    /// <remarks>
    /// Time before pause intervals or Host Sessions were recorded is unknown, so only the window after both is measured.
    /// A reason's pause time that falls in downtime is left out: dispatch was not running to be held.
    /// </remarks>
    private async Task<IEnumerable<WorkerMetric>> DispatchPausedHoursAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        DispatchPauseHistory pauses = await GetDispatchPauseIntervalsAsync(from, to, cancellationToken);
        DowntimeHistory downtime = await GetDowntimeIntervalsAsync(from, to, cancellationToken);
        DateTimeOffset measuredFrom = new[] { from, pauses.IntervalsRecordedSince, downtime.SessionsRecordedSince }.Max();

        if (measuredFrom >= to)
        {
            return PauseReasons.Select(reason => new WorkerMetric(
                WorkerMetricIds.DispatchPausedHours(reason.Token),
                value: null,
                denominator: null,
                runIds: [],
                noData: true));
        }

        TimeRange measured = new(measuredFrom, to);
        List<TimeRange> down = [.. downtime.Intervals.Select(i => new TimeRange(i.StartedAt, i.EndedAt))];
        TimeSpan downLength = TimeRange.UnionLength(down, measured);

        return PauseReasons.Select(reason =>
        {
            IEnumerable<TimeRange> held = pauses.Intervals
                .Where(i => i.Reason == reason.Reason)
                .Select(i => new TimeRange(i.StartedAt, i.EndedAt is { } ended && ended < to ? ended : to));
            TimeSpan heldWhileRunning = TimeRange.UnionLength(held.Concat(down), measured) - downLength;

            return new WorkerMetric(
                WorkerMetricIds.DispatchPausedHours(reason.Token),
                (decimal)heldWhileRunning.TotalHours,
                denominator: null,
                runIds: []);
        });
    }

    private static IEnumerable<WorkerMetric> Verdicts(IReadOnlyList<RunRow> rows)
    {
        foreach (IGrouping<string, RunRow> role in ByRole(rows))
        {
            int roleRuns = role.Count();
            foreach ((RunVerdictStatus? status, string token) in VerdictStates)
            {
                List<RunRow> inState = [.. role.Where(row => row.VerdictStatus == status)];
                yield return new WorkerMetric(WorkerMetricIds.Verdicts(role.Key, token), inState.Count, roleRuns, RunIds(inState));
            }
        }
    }

    private static IEnumerable<WorkerMetric> Spend(IReadOnlyList<RunRow> rows)
    {
        foreach ((WorkerRunDimension dimension, Func<RunRow, string> key) in Dimensions)
        {
            foreach (IGrouping<string, RunRow> group in rows.GroupBy(key).OrderBy(group => group.Key, StringComparer.Ordinal))
            {
                List<RunRow> groupRows = [.. group];
                foreach ((WorkerTokenKind kind, Func<RunRow, decimal?> read) in TokenBuckets)
                {
                    yield return Sum(WorkerMetricIds.Tokens(kind, dimension, group.Key), groupRows, read);
                }

                yield return Sum(WorkerMetricIds.Cost(dimension, group.Key), groupRows, row => row.TotalCostUsd);
                yield return Sum(WorkerMetricIds.Turns(dimension, group.Key), groupRows, row => row.NumTurns);
            }
        }
    }

    /// <remarks>
    /// Keyed on the repository id the run stored, so a removed repository keeps its past cost. A run with no prepared
    /// repository (an audit, or a failed Prepare that ran no container) is in no repository's cost or unknown count.
    /// </remarks>
    private static IEnumerable<WorkerMetric> CostByRepository(IReadOnlyList<RunRow> rows) =>
        rows.Where(row => row.PreparedRepositoryId is not null)
            .GroupBy(row => row.PreparedRepositoryId!.Value)
            .OrderBy(group => group.Key.Value)
            .Select(group => Sum(
                WorkerMetricIds.Cost(WorkerRunDimension.Repository, group.Key.Value.ToString()),
                [.. group],
                row => row.TotalCostUsd,
                repositoryId: group.Key));

    /// <remarks>
    /// A run keeps the issue id it was dispatched for after the issue is deleted, so its spend stays listed under that id;
    /// the caller decides which issues it divides by.
    /// </remarks>
    private static IEnumerable<WorkerMetric> SpendByIssue(IReadOnlyList<RunRow> rows) =>
        rows.Where(row => row.IssueId is not null)
            .GroupBy(row => row.IssueId!.Value)
            .Select(group => Sum(WorkerMetricIds.SpendByIssue, [.. group], row => row.TotalCostUsd, group.Key.Value));

    /// <summary>
    /// The known runs' sum, with the runs that recorded no figure counted as unknown (<see cref="TokenTotal"/>): the value
    /// is unknown when no run recorded it.
    /// </summary>
    private static WorkerMetric Sum(
        WorkerMetricDefinition definition,
        IReadOnlyList<RunRow> rows,
        Func<RunRow, decimal?> read,
        Guid? issueId = null,
        MonitoredRepositoryId? repositoryId = null)
    {
        List<decimal> known = [.. rows.Select(read).OfType<decimal>()];
        int unknown = rows.Count - known.Count;
        decimal? value = known.Count == 0 && unknown > 0 ? null : known.Sum();
        return new WorkerMetric(definition, value, known.Count, RunIds(rows), issueId, unknown, repositoryId);
    }

    /// <remarks>
    /// The reason is derived from the run's state, not stored: a failed run names its failure category, a carried approval
    /// ran no container, and any other run printed no result line.
    /// </remarks>
    private static IEnumerable<WorkerMetric> CostUnavailable(IReadOnlyList<RunRow> rows) =>
        rows.Where(row => row.TotalCostUsd is null)
            .GroupBy(UnavailableReason)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new WorkerMetric(WorkerMetricIds.CostUnavailable(group.Key), group.Count(), rows.Count, RunIds(group)));

    private static string UnavailableReason(RunRow row) =>
        row.Reason is not null
            ? row.Reason.CategoryToken
            : row.Role == WorkerRole.Review && row.ReviewVerdict is { CarriedFrom: not null }
                ? "carried_approval"
                : "no_result_summary";

    private static IEnumerable<WorkerMetric> ToolErrors(IReadOnlyList<RunRow> rows)
    {
        List<(RunRow Row, ToolErrorCounts Counts)> known = [.. rows.Where(row => row.ToolErrors is not null).Select(row => (row, row.ToolErrors!))];
        int unknown = rows.Count - known.Count;

        IEnumerable<WorkerMetric> Count(
            Func<ToolErrorCounts, IReadOnlyDictionary<string, int>> select,
            Func<string, WorkerMetricDefinition> occurrences,
            Func<string, WorkerMetricDefinition> runsAffected)
        {
            IEnumerable<IGrouping<string, (RunRow Row, int Count)>> byName = known
                .SelectMany(entry => select(entry.Counts).Select(pair => (pair.Key, (entry.Row, pair.Value))))
                .GroupBy(entry => entry.Key, entry => entry.Item2, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal);

            foreach (IGrouping<string, (RunRow Row, int Count)> name in byName)
            {
                List<RunRow> affected = [.. name.Select(entry => entry.Row)];
                yield return new WorkerMetric(occurrences(name.Key), name.Sum(entry => entry.Count), known.Count, RunIds(affected), unknownCount: unknown);
                yield return new WorkerMetric(runsAffected(name.Key), affected.Count, known.Count, RunIds(affected), unknownCount: unknown);
            }
        }

        return Count(counts => counts.MissingBinaries, WorkerMetricIds.MissingBinaries, WorkerMetricIds.RunsWithMissingBinary)
            .Concat(Count(counts => counts.FailedToolCalls, WorkerMetricIds.FailedToolCalls, WorkerMetricIds.RunsWithFailedCall))
            .Concat(RunsWithAnyFailedCall(known.Select(entry => entry.Row), known.Count, unknown))
            .Concat(StructuredOutputViolations(rows));
    }

    /// <remarks>
    /// The per-tool entries cannot be summed into this figure, since a run with failed calls of two tools is in both.
    /// Emitted whenever the window has runs, so a window with no failed call reads 0 rather than no data.
    /// </remarks>
    private static IEnumerable<WorkerMetric> RunsWithAnyFailedCall(IEnumerable<RunRow> known, int knownCount, int unknown)
    {
        if (knownCount + unknown == 0)
        {
            yield break;
        }

        List<RunRow> affected = [.. known.Where(row => row.ToolErrors!.FailedToolCalls.Values.Any(count => count > 0))];
        decimal? value = knownCount == 0 ? null : affected.Count;
        yield return new WorkerMetric(
            WorkerMetricIds.RunsWithFailedCall(WorkerMetricIds.AllToolsKey),
            value,
            knownCount,
            RunIds(affected),
            unknownCount: unknown);
    }

    private static IEnumerable<WorkerMetric> StructuredOutputViolations(IReadOnlyList<RunRow> rows)
    {
        foreach (IGrouping<string, RunRow> role in ByRole(rows))
        {
            List<RunRow> known = [.. role.Where(row => row.ToolErrors is not null)];
            int unknown = role.Count() - known.Count;

            IEnumerable<IGrouping<string, RunRow>> byPath = known
                .SelectMany(row => row.ToolErrors!.StructuredOutputViolations.Keys.Select(path => (Path: path, Row: row)))
                .GroupBy(entry => entry.Path, entry => entry.Row, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal);

            foreach (IGrouping<string, RunRow> path in byPath)
            {
                List<RunRow> affected = [.. path];
                yield return new WorkerMetric(
                    WorkerMetricIds.StructuredOutputViolations(role.Key, path.Key),
                    affected.Count,
                    known.Count,
                    RunIds(affected),
                    unknownCount: unknown);
            }
        }
    }

    private static IEnumerable<WorkerMetric> Friction(IReadOnlyList<RunRow> rows)
    {
        if (rows.Count == 0)
        {
            yield break;
        }

        List<RunRow> known = [.. rows.Where(row => row.Friction is not null)];
        int unknown = rows.Count - known.Count;

        foreach (string token in FrictionCategoryTokens.All)
        {
            FrictionCategory category = FrictionCategoryTokens.FromToken(token)!.Value;
            List<RunRow> reporting = [.. known.Where(row => row.Friction!.Any(item => item.Category == category))];
            int items = known.Sum(row => row.Friction!.Count(item => item.Category == category));
            yield return new WorkerMetric(WorkerMetricIds.Friction(token), items, known.Count, RunIds(reporting), unknownCount: unknown);
        }
    }

    /// <remarks>
    /// A carried approval completes a review without a container and repeats the verdict of the review it names, so only
    /// a verdict a review run returned itself is counted.
    /// </remarks>
    private static IEnumerable<WorkerMetric> ReviewFindings(IReadOnlyList<RunRow> rows)
    {
        List<(RunRow Row, RecordedReviewVerdict Verdict)> reviews =
        [
            .. rows
                .Where(row => row.Role == WorkerRole.Review && row.ReviewVerdict is { CarriedFrom: null })
                .Select(row => (row, row.ReviewVerdict!)),
        ];
        if (reviews.Count == 0)
        {
            yield break;
        }

        List<(RunRow Row, ReviewFinding Finding)> findings =
            [.. reviews.SelectMany(review => review.Verdict.Findings.Select(finding => (review.Row, finding)))];

        WorkerMetric Findings(WorkerMetricDefinition definition, Func<ReviewFinding, bool> matches)
        {
            List<(RunRow Row, ReviewFinding Finding)> matching = [.. findings.Where(entry => matches(entry.Finding))];
            return new WorkerMetric(definition, matching.Count, reviews.Count, RunIds(matching.Select(entry => entry.Row).Distinct()));
        }

        foreach (KeyValuePair<string, ReviewCategory> category in ReviewVerdict.CategoryTokens)
        {
            yield return Findings(WorkerMetricIds.ReviewFindingsByCategory(category.Key), finding => finding.Category == category.Value);
        }

        IEnumerable<string> principles = findings
            .Select(entry => PrincipleKey(entry.Finding))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        foreach (string principle in principles)
        {
            yield return Findings(WorkerMetricIds.ReviewFindingsByPrinciple(principle), finding => PrincipleKey(finding) == principle);
        }

        foreach (KeyValuePair<string, ReviewSeverity> severity in ReviewVerdict.SeverityTokens)
        {
            yield return Findings(WorkerMetricIds.ReviewFindingsBySeverity(severity.Key), finding => finding.Severity == severity.Value);
        }

        foreach ((ReviewVerdictOutcome outcome, string token) in ReviewOutcomes)
        {
            List<RunRow> withOutcome = [.. reviews.Where(review => review.Verdict.Outcome == outcome).Select(review => review.Row)];
            yield return new WorkerMetric(WorkerMetricIds.ReviewOutcomes(token), withOutcome.Count, reviews.Count, RunIds(withOutcome));
        }
    }

    /// <remarks>
    /// Only runs of roles that carry Language Rules count; a carried approval ran no container, so it is left out. A
    /// rule that only failed still gets an entry, with no loading run.
    /// </remarks>
    private static IEnumerable<WorkerMetric> LanguageLoadCounts(IReadOnlyList<RunRow> rows)
    {
        List<RunRow> carrying =
        [
            .. rows.Where(row => row.Role.CarriesLanguageRules
                && !(row.Role == WorkerRole.Review && row.ReviewVerdict is { CarriedFrom: not null })),
        ];
        List<(RunRow Row, LanguageLoads Loads)> known =
            [.. carrying.Where(row => row.LanguageLoads is not null).Select(row => (row, row.LanguageLoads!))];
        int unknown = carrying.Count - known.Count;

        IEnumerable<WorkerMetric> Loaded(
            Func<LanguageLoads, IEnumerable<string>> named,
            Func<LanguageLoads, IReadOnlyList<string>> loaded,
            Func<string, WorkerMetricDefinition> definition)
        {
            IEnumerable<string> names = known
                .SelectMany(entry => named(entry.Loads))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal);

            foreach (string name in names)
            {
                List<RunRow> loading = [.. known.Where(entry => loaded(entry.Loads).Contains(name, StringComparer.Ordinal)).Select(entry => entry.Row)];
                yield return new WorkerMetric(definition(name), loading.Count, known.Count, RunIds(loading), unknownCount: unknown);
            }
        }

        return Loaded(loads => loads.Loaded.Concat(loads.Failed), loads => loads.Loaded, WorkerMetricIds.LanguageRuleLoaded)
            .Concat(Loaded(loads => loads.Skills, loads => loads.Skills, WorkerMetricIds.LanguageSkillLoaded));
    }

    /// <remarks>
    /// A carried approval ran no container, so it is left out of every phase. A run counts in a phase only when it
    /// reached both its ends; a run missing either counts as unknown, never as zero.
    /// </remarks>
    private static IEnumerable<WorkerMetric> Phases(IReadOnlyList<RunRow> rows, DateTimeOffset to)
    {
        List<RunRow> ran = [.. rows.Where(row => !IsCarriedApproval(row))];
        bool beforeContainerTimes = to <= WorkerMetricIds.ContainerTimesRecordedSince;

        IEnumerable<WorkerMetric> Phase(
            WorkerMetricDefinition p50,
            WorkerMetricDefinition p90,
            IReadOnlyList<RunRow> population,
            Func<RunRow, DateTimeOffset?> start,
            Func<RunRow, DateTimeOffset?> end,
            bool needsContainerTimes = false)
        {
            List<(RunRow Row, decimal Seconds)> reached =
            [
                .. population
                    .Where(row => start(row) is not null && end(row) is not null)
                    .Select(row => (row, (decimal)(end(row)!.Value - start(row)!.Value).TotalSeconds)),
            ];
            int unknown = population.Count - reached.Count;
            return Percentiles(p50, p90, reached, unknown, noData: needsContainerTimes && beforeContainerTimes);
        }

        IEnumerable<WorkerMetric> single =
        [
            .. Phase(WorkerMetricIds.ClaimPhaseP50, WorkerMetricIds.ClaimPhaseP90, ran, row => row.CreatedAt, row => row.StartAttemptedAt),
            .. Phase(WorkerMetricIds.StartPhaseP50, WorkerMetricIds.StartPhaseP90, ran, row => row.StartAttemptedAt, row => row.StartedAt, needsContainerTimes: true),
            .. Phase(WorkerMetricIds.PublishPhaseP50, WorkerMetricIds.PublishPhaseP90, ran, row => row.ExitedAt, row => row.PublishedAt, needsContainerTimes: true),
            .. Phase(WorkerMetricIds.SettlePhaseP50, WorkerMetricIds.SettlePhaseP90, ran, row => row.PublishedAt, row => row.EndedAt),
        ];

        IEnumerable<WorkerMetric> agent = ByRole(ran).SelectMany(role => Phase(
            WorkerMetricIds.AgentPhaseP50(role.Key),
            WorkerMetricIds.AgentPhaseP90(role.Key),
            [.. role],
            row => row.StartedAt,
            row => row.ExitedAt,
            needsContainerTimes: true));

        return single.Concat(agent);
    }

    /// <remarks>
    /// A carried approval did run a real Prepare, so it counts here. A run with no recorded Prepare time cannot tell
    /// "ran none" from "ended before it was kept", so the population is the runs that recorded it and none is unknown. A
    /// run with no prepared repository (its Prepare failed, or a retrospective's audit Prepare) counts only in the total.
    /// </remarks>
    private static IEnumerable<WorkerMetric> PrepareTimes(IReadOnlyList<RunRow> rows)
    {
        List<(RunRow Row, decimal Seconds)> timed =
            [.. rows.Where(row => row.PrepareMs is not null).Select(row => (row, row.PrepareMs!.Value / 1000m))];

        yield return Percentile(WorkerMetricIds.PrepareP90, 90, timed, unknownCount: 0);

        IEnumerable<IGrouping<MonitoredRepositoryId, (RunRow Row, decimal Seconds)>> byRepository = timed
            .Where(entry => entry.Row.PreparedRepositoryId is not null)
            .GroupBy(entry => entry.Row.PreparedRepositoryId!.Value)
            .OrderBy(group => group.Key.Value);
        foreach (IGrouping<MonitoredRepositoryId, (RunRow Row, decimal Seconds)> repository in byRepository)
        {
            yield return Percentile(WorkerMetricIds.PrepareP90, 90, [.. repository], unknownCount: 0, repository.Key);
        }
    }

    /// <remarks>Only a run that scanned records the time, so the population is those runs and none is unknown.</remarks>
    private static IEnumerable<WorkerMetric> DependencyScanTimes(IReadOnlyList<RunRow> rows)
    {
        List<(RunRow Row, decimal Seconds)> timed =
            [.. rows.Where(row => row.DependencyScanMs is not null).Select(row => (row, row.DependencyScanMs!.Value / 1000m))];
        return Percentiles(WorkerMetricIds.DependencyScanP50, WorkerMetricIds.DependencyScanP90, timed, unknownCount: 0);
    }

    private static IEnumerable<WorkerMetric> Percentiles(
        WorkerMetricDefinition p50,
        WorkerMetricDefinition p90,
        IReadOnlyList<(RunRow Row, decimal Seconds)> timed,
        int unknownCount,
        bool noData = false)
    {
        yield return Percentile(p50, 50, timed, unknownCount, noData: noData);
        yield return Percentile(p90, 90, timed, unknownCount, noData: noData);
    }

    /// <summary>The nearest-rank percentile of the timed runs' seconds, unknown when no run was timed.</summary>
    private static WorkerMetric Percentile(
        WorkerMetricDefinition definition,
        int percentile,
        IReadOnlyList<(RunRow Row, decimal Seconds)> timed,
        int unknownCount,
        MonitoredRepositoryId? repositoryId = null,
        bool noData = false)
    {
        List<decimal> sorted = [.. timed.Select(entry => entry.Seconds).Order()];
        decimal? value = sorted.Count == 0 ? null : sorted[(int)Math.Ceiling(percentile / 100m * sorted.Count) - 1];
        return new WorkerMetric(
            definition,
            value,
            sorted.Count,
            RunIds(timed.Select(entry => entry.Row)),
            unknownCount: unknownCount,
            repositoryId: repositoryId,
            noData: noData);
    }

    private static bool IsCarriedApproval(RunRow row) =>
        row.Role == WorkerRole.Review && row.ReviewVerdict is { CarriedFrom: not null };

    private static string PrincipleKey(ReviewFinding finding) =>
        string.IsNullOrEmpty(finding.Rule?.Principle) ? WorkerMetricIds.NoPrincipleKey : finding.Rule.Principle;

    private static WorkerNeverUsedTokens NeverRaised(WorkerMetricDefinition definition, IEnumerable<string> raised)
    {
        HashSet<string> raisedTokens = new(raised, StringComparer.Ordinal);
        List<string> declared = [.. FailureCategory.All.Select(category => category.Value)];
        return new WorkerNeverUsedTokens(definition, [.. declared.Where(token => !raisedTokens.Contains(token))], declared.Count);
    }

    private static WorkerNeverUsedTokens RaisedOnlyBeforeWindow(IEnumerable<string> raisedBefore, IEnumerable<string> raisedInWindow)
    {
        HashSet<string> before = new(raisedBefore, StringComparer.Ordinal);
        HashSet<string> inWindow = new(raisedInWindow, StringComparer.Ordinal);
        List<string> declared = [.. FailureCategory.All.Select(category => category.Value)];
        return new WorkerNeverUsedTokens(
            WorkerMetricIds.NeverUsedFailureCategoriesWindowBeyondEver,
            [.. declared.Where(token => before.Contains(token) && !inWindow.Contains(token))],
            declared.Count);
    }

    /// <summary>The runs' ids newest first; every row list here is already ordered newest first.</summary>
    private static List<WorkerRunId> RunIds(IEnumerable<RunRow> rows) => [.. rows.Select(row => row.Id)];

    private sealed record RaisedReason(DateTimeOffset FailedAt, FailureReason Reason);

    private sealed record RunTime(WorkerRunId Id, DateTimeOffset EndedAt);

    /// <summary>A run's slot span ends; <see cref="EndedAt"/> is its completion or failure, null while unpublished.</summary>
    private sealed record SpanRow(
        WorkerRunId Id,
        WorkerRole Role,
        DateTimeOffset CreatedAt,
        DateTimeOffset? ExitedAt,
        DateTimeOffset? EndedAt);

    private sealed record ReviewTime(WorkerRunId Id, IssueId IssueId, DateTimeOffset CompletedAt);

    private sealed record RunRow(
        WorkerRunId Id,
        IssueId? IssueId,
        WorkerRole Role,
        DateTimeOffset EndedAt,
        FailureReason? Reason,
        RunVerdictStatus? VerdictStatus,
        ImplementDemand? Demand,
        string? Model,
        DispatchContextKind? Kind,
        int? InputTokens,
        int? CacheReadInputTokens,
        int? CacheCreationInputTokens,
        int? OutputTokens,
        decimal? TotalCostUsd,
        int? NumTurns,
        ToolErrorCounts? ToolErrors,
        IReadOnlyList<FrictionItem>? Friction,
        RecordedReviewVerdict? ReviewVerdict,
        IReadOnlyList<string>? LanguageRulesLoaded,
        IReadOnlyList<string>? LanguageSkillsLoaded,
        IReadOnlyList<string>? LanguageRulesFailed,
        DateTimeOffset CreatedAt,
        DateTimeOffset? StartAttemptedAt,
        DateTimeOffset? StartedAt,
        DateTimeOffset? ExitedAt,
        DateTimeOffset? PublishedAt,
        long? PrepareMs,
        long? DependencyScanMs,
        MonitoredRepositoryId? PreparedRepositoryId)
    {
        public LanguageLoads? LanguageLoads { get; } =
            LanguageLoads.FromStored(LanguageRulesLoaded, LanguageSkillsLoaded, LanguageRulesFailed);
    }
}
