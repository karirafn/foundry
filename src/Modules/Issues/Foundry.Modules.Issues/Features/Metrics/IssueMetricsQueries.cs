using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Infrastructure;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Issues.Features.Metrics;

/// <summary>
/// Computes the lifecycle figures from the step transition rows entered in the window, never from rows before it, and
/// the question figures from the clarification logs. Revisions, rounds and flaky checks are repository-scoped: each is
/// returned over all repositories and once per repository with an issue in the window.
/// </summary>
internal sealed class IssueMetricsQueries(DbContext db, IWorkerRunQueries workerRunQueries) : IIssueMetricsQueries
{
    /// <summary>The longest reply, after trimming, that still counts as a bare reply to a question round.</summary>
    private const int BareReplyMaxLength = 10;

    private const string TriageInProgressState = "triage_in_progress";
    private const string FreshRunKind = "fresh";
    private const string ReviewQueuedState = "review_queued";
    private const string ReviewState = "review";
    private const string RevisionQueuedState = "revision_queued";
    private const string ReviewFeedbackCause = "review_feedback";
    private const string StillFailingCause = "still_failing";
    private const string BranchDivergedState = "branch_diverged";

    /// <summary>The revision trigger kinds that escalate the implement demand (<see cref="Issue.DemandEscalationCause"/>).</summary>
    private static readonly string[] EscalatingTriggers = ["review_findings", "failed_checks"];

    /// <summary>The states an issue waits in for a free Worker Slot; a run of them ends at a claim.</summary>
    private static readonly string[] ReadyStates =
        ["queued", "continuation_queued", "revision_queued", "triage_queued", "review_queued"];

    /// <summary>The claim states, each naming the queue whose ready stay it ends.</summary>
    private static readonly Dictionary<string, ReadyQueue> ClaimQueues = new(StringComparer.Ordinal)
    {
        ["triage_in_progress"] = ReadyQueue.Triage,
        ["in_progress"] = ReadyQueue.Implement,
        ["revision_in_progress"] = ReadyQueue.Implement,
        ["review_in_progress"] = ReadyQueue.Review,
    };

    public async Task<IssueLifecycleMetrics> GetLifecycleMetricsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        EnsureWindow(from, to);

        List<IssueStepTransition> rows = await RowsInWindow(from, to)
            .OrderBy(t => t.Sequence)
            .ToListAsync(cancellationToken);

        // A round's first row is a revision start; a round that began before the window has its first row outside it.
        List<long> roundStarts = await RowsInWindow(from, to)
            .Where(t => t.Round > 1)
            .Where(t => !db.Set<IssueStepTransition>()
                .Any(earlier => earlier.IssueId == t.IssueId && earlier.Round == t.Round && earlier.Sequence < t.Sequence))
            .Select(t => t.Sequence)
            .ToListAsync(cancellationToken);

        List<Issue> issues = await db.Set<Issue>().AsNoTracking().ToListAsync(cancellationToken);
        Dictionary<IssueId, Issue> issuesById = issues.ToDictionary(issue => issue.Id);

        List<string> statesEver = await db.Set<IssueStepTransition>()
            .Select(t => t.State)
            .Distinct()
            .ToListAsync(cancellationToken);
        List<StateCause> pairsEver = await db.Set<IssueStepTransition>()
            .Where(t => t.Cause != null)
            .Select(t => new StateCause(t.State, t.Cause!))
            .Distinct()
            .ToListAsync(cancellationToken);
        List<string> statesBefore = await db.Set<IssueStepTransition>()
            .Where(t => t.EnteredAt < from)
            .Select(t => t.State)
            .Distinct()
            .ToListAsync(cancellationToken);
        List<StateCause> pairsBefore = await db.Set<IssueStepTransition>()
            .Where(t => t.EnteredAt < from && t.Cause != null)
            .Select(t => new StateCause(t.State, t.Cause!))
            .Distinct()
            .ToListAsync(cancellationToken);

        List<IssueLog> logs =
        [
            .. rows
                .GroupBy(row => row.IssueId)
                .Select(group => new IssueLog(
                    group.Key,
                    issuesById.TryGetValue(group.Key, out Issue? issue) ? issue.MonitoredRepositoryId : null,
                    [.. group])),
        ];
        HashSet<long> roundStartSequences = [.. roundStarts];

        List<IssueStepTransition> firstTriageClaims = await RowsInWindow(from, to)
            .Where(t => t.State == TriageInProgressState)
            .Where(t => !db.Set<IssueStepTransition>()
                .Any(earlier => earlier.IssueId == t.IssueId && earlier.State == TriageInProgressState && earlier.Sequence < t.Sequence))
            .ToListAsync(cancellationToken);
        List<DateTimeOffset> firstTransition = await db.Set<IssueStepTransition>()
            .OrderBy(t => t.Sequence)
            .Select(t => t.EnteredAt)
            .Take(1)
            .ToListAsync(cancellationToken);

        HashSet<IssueId> pushedIssueIds =
        [
            .. rows.Where(IsAfterRun).Select(row => row.IssueId),
        ];
        List<IssueStepTransition> pushedLogRows = pushedIssueIds.Count == 0
            ? []
            : await db.Set<IssueStepTransition>()
                .AsNoTracking()
                .Where(t => pushedIssueIds.Contains(t.IssueId) && t.EnteredAt < to)
                .OrderBy(t => t.Sequence)
                .ToListAsync(cancellationToken);
        List<Push> pushes = PushesInWindow(pushedLogRows, issuesById, from);

        List<IssueMetric> metrics =
        [
            .. Scoped(logs, (scope, repositoryId) => Revisions(scope, roundStartSequences, repositoryId)),
            .. Scoped(logs, Rounds),
            .. Questions(issues, logs.Count, from, to),
            .. Demand(issues, rows, issuesById, logs.Count, from, to),
            .. TimeInStep(logs),
            .. Interventions(rows),
            .. Scoped(logs, FlakyChecks),
            .. DetectionToClaim(firstTriageClaims, issuesById, firstTransition.Count == 0 ? null : firstTransition[0]),
            .. ChecksPass(pushes),
            .. OutsideCommits(pushedLogRows, pushedIssueIds, issuesById, from),
        ];

        IssueNeverUsedTokens[] neverUsed =
        [
            NeverUsed(IssueMetricIds.NeverUsedStatesEver, DeclaredTransitionCauses.States, statesEver),
            UsedOnlyBeforeWindow(
                IssueMetricIds.NeverUsedStatesWindowBeyondEver,
                DeclaredTransitionCauses.States,
                statesBefore,
                rows.Select(row => row.State)),
            NeverUsed(
                IssueMetricIds.NeverUsedCausesEver,
                DeclaredTransitionCauses.Pairs,
                pairsEver.Select(pair => DeclaredTransitionCauses.PairToken(pair.State, pair.Cause))),
            UsedOnlyBeforeWindow(
                IssueMetricIds.NeverUsedCausesWindowBeyondEver,
                DeclaredTransitionCauses.Pairs,
                pairsBefore.Select(pair => DeclaredTransitionCauses.PairToken(pair.State, pair.Cause)),
                rows.Where(row => row.Cause is not null)
                    .Select(row => DeclaredTransitionCauses.PairToken(row.State, row.Cause!))),
        ];

        return new IssueLifecycleMetrics(from, to, metrics, neverUsed);
    }

    public async Task<IReadOnlyList<IssueId>> GetCompletedIssueIdsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        EnsureWindow(from, to);

        List<IssueStepTransition> completed = await RowsInWindow(from, to)
            .Where(t => t.State == DeclaredTransitionCauses.CompletedState)
            .ToListAsync(cancellationToken);

        return
        [
            .. completed
                .GroupBy(row => row.IssueId)
                .OrderByDescending(group => group.Max(row => row.EnteredAt))
                .Select(group => group.Key),
        ];
    }

    public async Task<int> CountFinishedIssuesAsync(DateTimeOffset? since, CancellationToken cancellationToken)
    {
        // The issue's entry time is the entered-at its newest transition row copies, and it also holds for an issue that
        // finished before the transition log existed. Terminality is decided by the same rule that raises IssueFinished.
        List<Issue> issues = await db.Set<Issue>().AsNoTracking().ToListAsync(cancellationToken);
        int finished = 0;

        foreach (Issue issue in issues.Where(issue => since is null || issue.EnteredStateAt >= since))
        {
            string? outcome = await IssueFinishedRaiser.OutcomeOfAsync(
                issue,
                async (failed, schedule) => schedule.IsExhausted(await workerRunQueries.CountConsecutiveTransientRunsAsync(
                    failed.Id.Value,
                    schedule.MaxRetries,
                    cancellationToken)));

            if (outcome is not null)
            {
                finished++;
            }
        }

        return finished;
    }

    public async Task<IReadOnlyList<ReadyStay>> GetReadyStaysAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        EnsureWindow(from, to);

        List<IssueStepTransition> rows = await RowsInWindow(from, to)
            .OrderBy(t => t.Sequence)
            .ToListAsync(cancellationToken);

        // An issue whose last row before the window is ready started its first ready run in the window before it.
        HashSet<IssueId> readyAtWindowStart =
        [
            .. await db.Set<IssueStepTransition>()
                .AsNoTracking()
                .Where(t => t.EnteredAt < from && ReadyStates.Contains(t.State))
                .Where(t => !db.Set<IssueStepTransition>()
                    .Any(later => later.IssueId == t.IssueId && later.EnteredAt < from && later.Sequence > t.Sequence))
                .Select(t => t.IssueId)
                .ToListAsync(cancellationToken),
        ];

        HashSet<IssueId> issueIds = [.. rows.Select(row => row.IssueId)];
        Dictionary<IssueId, MonitoredRepositoryId> repositories = await db.Set<Issue>()
            .AsNoTracking()
            .Where(issue => issueIds.Contains(issue.Id))
            .ToDictionaryAsync(issue => issue.Id, issue => issue.MonitoredRepositoryId, cancellationToken);

        List<ReadyStay> stays = [];
        foreach (IGrouping<IssueId, IssueStepTransition> log in rows.GroupBy(row => row.IssueId))
        {
            if (!repositories.TryGetValue(log.Key, out MonitoredRepositoryId repositoryId))
            {
                continue;
            }

            IssueStepTransition? runStart = null;
            bool startedBeforeWindow = readyAtWindowStart.Contains(log.Key);

            foreach (IssueStepTransition row in log)
            {
                if (ReadyStates.Contains(row.State))
                {
                    runStart ??= row;
                    continue;
                }

                if (runStart is not null && !startedBeforeWindow && ClaimQueues.TryGetValue(row.State, out ReadyQueue queue))
                {
                    stays.Add(new ReadyStay(log.Key, repositoryId, queue, runStart.EnteredAt, row.EnteredAt));
                }

                runStart = null;
                startedBeforeWindow = false;
            }
        }

        return [.. stays.OrderBy(stay => stay.StartedAt)];
    }

    public async Task<IReadOnlyList<PersonReviewHistory>> GetPersonReviewHistoryAsync(
        IReadOnlyCollection<IssueId> issueIds,
        CancellationToken cancellationToken)
    {
        if (issueIds.Count == 0)
        {
            return [];
        }

        List<IssueId> ids = [.. issueIds.Distinct()];
        List<IssueStepTransition> rows = await db.Set<IssueStepTransition>()
            .AsNoTracking()
            .Where(t => ids.Contains(t.IssueId))
            .OrderBy(t => t.Sequence)
            .ToListAsync(cancellationToken);

        List<PersonReviewHistory> histories = [];
        foreach (IGrouping<IssueId, IssueStepTransition> log in rows.GroupBy(row => row.IssueId))
        {
            List<PersonReviewStay> stays = [];
            List<DateTimeOffset> feedback = [];
            DateTimeOffset? enteredReview = null;

            foreach (IssueStepTransition row in log)
            {
                if (row.State == ReviewState)
                {
                    enteredReview ??= row.EnteredAt;
                    continue;
                }

                if (enteredReview is { } entered)
                {
                    stays.Add(new PersonReviewStay(entered, row.EnteredAt));
                    enteredReview = null;
                }

                if (row.State == RevisionQueuedState && row.Cause == ReviewFeedbackCause)
                {
                    feedback.Add(row.EnteredAt);
                }
            }

            if (enteredReview is { } stillInReview)
            {
                stays.Add(new PersonReviewStay(stillInReview, null));
            }

            histories.Add(new PersonReviewHistory(log.Key, stays, feedback));
        }

        return histories;
    }

    public async Task<IReadOnlyList<MergedIssue>> GetMergedIssuesAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        EnsureWindow(from, to);

        // The SQLite provider cannot translate a DateTimeOffset comparison, so the window is applied after the read.
        List<CompletedIssue> merged = await db.Set<CompletedIssue>()
            .AsNoTracking()
            .Where(issue => issue.PullRequestMerged)
            .ToListAsync(cancellationToken);

        return
        [
            .. merged
                .Where(issue => issue.CompletedAt >= from && issue.CompletedAt < to)
                .OrderByDescending(issue => issue.CompletedAt)
                .Select(issue => new MergedIssue(
                    issue.Id,
                    issue.MonitoredRepositoryId,
                    issue.CompletedAt,
                    KindToken(issue.KindClassification))),
        ];
    }

    private static string? KindToken(KindClassification classification) => classification switch
    {
        KindClassification.Labelled labelled => labelled.Kind.Value,
        KindClassification.Triaged triaged => triaged.Kind.Value,
        _ => null,
    };

    private static void EnsureWindow(DateTimeOffset from, DateTimeOffset to)
    {
        if (to <= from)
        {
            throw new ArgumentException($"The window must end after it starts; it runs from {from:O} to {to:O}.", nameof(to));
        }
    }

    private IQueryable<IssueStepTransition> RowsInWindow(DateTimeOffset from, DateTimeOffset to) =>
        db.Set<IssueStepTransition>()
            .AsNoTracking()
            .Where(t => t.EnteredAt >= from && t.EnteredAt < to);

    private static IEnumerable<IssueMetric> Scoped(
        IReadOnlyList<IssueLog> logs,
        Func<IReadOnlyList<IssueLog>, MonitoredRepositoryId?, IEnumerable<IssueMetric>> compute)
    {
        IEnumerable<IssueMetric> all = compute(logs, null);
        IEnumerable<IssueMetric> perRepository = logs
            .Where(log => log.RepositoryId is not null)
            .GroupBy(log => log.RepositoryId!.Value)
            .SelectMany(group => compute([.. group], group.Key));
        return all.Concat(perRepository);
    }

    private static IEnumerable<IssueMetric> Revisions(
        IReadOnlyList<IssueLog> logs,
        HashSet<long> roundStartSequences,
        MonitoredRepositoryId? repositoryId)
    {
        List<IssueStepTransition> starts =
        [
            .. logs.SelectMany(log => log.Rows).Where(row => roundStartSequences.Contains(row.Sequence)),
        ];
        int unknown = starts.Count(row => row.Cause is null);
        IEnumerable<string> triggers = DeclaredTransitionCauses.RevisionTriggerKinds
            .Concat(starts.Where(row => row.Cause is not null).Select(row => row.Cause!))
            .Distinct(StringComparer.Ordinal);

        foreach (string trigger in triggers)
        {
            Evidence evidence = new();
            foreach (IssueStepTransition row in starts.Where(row => row.Cause == trigger))
            {
                evidence.Add(row.IssueId, row.EnteredAt);
            }

            yield return new IssueMetric(
                IssueMetricIds.RevisionsByTrigger(trigger),
                evidence.Occurrences,
                starts.Count,
                evidence.NewestFirst,
                repositoryId,
                unknown);
        }
    }

    private static IEnumerable<IssueMetric> Rounds(IReadOnlyList<IssueLog> logs, MonitoredRepositoryId? repositoryId)
    {
        List<(IssueLog Log, int Round)> highest = [.. logs.Select(log => (log, log.Rows.Max(row => row.Round)))];
        int? max = highest.Count == 0 ? null : highest.Max(entry => entry.Round);

        yield return new IssueMetric(
            IssueMetricIds.RoundsMax,
            max,
            logs.Count,
            EvidenceOf(highest.Where(entry => entry.Round == max).Select(entry => entry.Log)).NewestFirst,
            repositoryId);

        foreach (IGrouping<int, (IssueLog Log, int Round)> group in highest.GroupBy(entry => entry.Round).OrderBy(group => group.Key))
        {
            Evidence evidence = EvidenceOf(group.Select(entry => entry.Log));
            yield return new IssueMetric(
                IssueMetricIds.RoundsDistribution(group.Key),
                evidence.Issues,
                logs.Count,
                evidence.NewestFirst,
                repositoryId);
        }
    }

    private static IEnumerable<IssueMetric> Questions(
        IReadOnlyList<Issue> issues,
        int issuesInWindow,
        DateTimeOffset from,
        DateTimeOffset to)
    {
        Evidence asked = new();
        Evidence bare = new();
        int answered = 0;

        foreach (Issue issue in issues)
        {
            foreach (Clarification.Asked round in issue.Clarifications.OfType<Clarification.Asked>())
            {
                if (InWindow(round.AskedAt, from, to))
                {
                    asked.Add(issue.Id, round.AskedAt);
                }

                if (round.AnsweredAt is not { } answeredAt || !InWindow(answeredAt, from, to))
                {
                    continue;
                }

                answered++;
                if (IsBareReply(round.Input))
                {
                    bare.Add(issue.Id, answeredAt);
                }
            }
        }

        yield return new IssueMetric(IssueMetricIds.QuestionRounds, asked.Occurrences, issuesInWindow, asked.NewestFirst);
        yield return new IssueMetric(IssueMetricIds.BareReplies, bare.Occurrences, answered, bare.NewestFirst);
    }

    private static bool IsBareReply(ClarificationInput? input) =>
        input is { Parts: [InputPart.Comments comments] } && comments.Text.Trim().Length <= BareReplyMaxLength;

    private static IEnumerable<IssueMetric> Demand(
        IReadOnlyList<Issue> issues,
        IReadOnlyList<IssueStepTransition> rows,
        Dictionary<IssueId, Issue> issuesById,
        int issuesInWindow,
        DateTimeOffset from,
        DateTimeOffset to)
    {
        List<Issue> escalated = [.. issues.Where(issue => issue.DemandEscalated)];
        List<Issue> inWindow =
        [
            .. escalated.Where(issue => issue.DemandEscalatedAt is { } at && InWindow(at, from, to)),
        ];
        // Legacy escalations predate the recorded time and are not backfilled; they stay unknown only
        // while the issue still has activity in the window, so they age out like null-actor rows.
        HashSet<IssueId> issuesWithRows = [.. rows.Select(row => row.IssueId)];
        int unknownTime = escalated.Count(issue => issue.DemandEscalatedAt is null && issuesWithRows.Contains(issue.Id));
        int unknownCause = inWindow.Count(issue => issue.DemandEscalationCause is null);

        yield return new IssueMetric(
            IssueMetricIds.DemandEscalations,
            inWindow.Count,
            issuesInWindow,
            EscalationEvidence(inWindow).NewestFirst,
            unknownCount: unknownTime);

        IEnumerable<string> causes = EscalatingTriggers
            .Concat(inWindow.Where(issue => issue.DemandEscalationCause is not null).Select(issue => issue.DemandEscalationCause!))
            .Distinct(StringComparer.Ordinal);
        foreach (string cause in causes)
        {
            Evidence evidence = EscalationEvidence(inWindow.Where(issue => issue.DemandEscalationCause == cause));
            yield return new IssueMetric(
                IssueMetricIds.DemandEscalationsByCause(cause),
                evidence.Issues,
                inWindow.Count,
                evidence.NewestFirst,
                unknownCount: unknownCause);
        }

        List<IssueStepTransition> demandingCompletions =
        [
            .. rows
                .Where(row => row.State == DeclaredTransitionCauses.CompletedState)
                .GroupBy(row => row.IssueId)
                .Select(group => group.MaxBy(row => row.Sequence)!)
                .Where(row => issuesById.TryGetValue(row.IssueId, out Issue? issue)
                    && issue.ImplementDemand == ImplementDemand.Demanding),
        ];
        Evidence withoutRevision = new();
        foreach (IssueStepTransition row in demandingCompletions.Where(row => row.Round == 1))
        {
            withoutRevision.Add(row.IssueId, row.EnteredAt);
        }

        yield return new IssueMetric(
            IssueMetricIds.DemandingWithoutRevision,
            withoutRevision.Issues,
            demandingCompletions.Count,
            withoutRevision.NewestFirst);
    }

    private static Evidence EscalationEvidence(IEnumerable<Issue> issues)
    {
        Evidence evidence = new();
        foreach (Issue issue in issues)
        {
            evidence.Add(issue.Id, issue.DemandEscalatedAt!.Value);
        }

        return evidence;
    }

    private static IEnumerable<IssueMetric> TimeInStep(IReadOnlyList<IssueLog> logs)
    {
        Dictionary<IssueLifecycleStep, List<Stay>> stays = [];

        foreach (IssueLog log in logs)
        {
            IssueStepTransition stayStart = log.Rows[0];
            foreach (IssueStepTransition row in log.Rows.Skip(1))
            {
                if (row.LifecycleStep == stayStart.LifecycleStep)
                {
                    continue;
                }

                if (!stays.TryGetValue(stayStart.LifecycleStep, out List<Stay>? finished))
                {
                    finished = [];
                    stays[stayStart.LifecycleStep] = finished;
                }

                finished.Add(new Stay(log.IssueId, stayStart.EnteredAt, (decimal)(row.EnteredAt - stayStart.EnteredAt).TotalSeconds));
                stayStart = row;
            }
        }

        // An issue never occupies the steps after Done: the Improvement module's record decides their status.
        foreach (IssueLifecycleStep step in Enum.GetValues<IssueLifecycleStep>().Where(step => step <= IssueLifecycleStep.Done))
        {
            List<Stay> finished = stays.GetValueOrDefault(step) ?? [];
            List<decimal> seconds = [.. finished.Select(stay => stay.Seconds).Order()];
            Evidence evidence = new();
            foreach (Stay stay in finished)
            {
                evidence.Add(stay.IssueId, stay.StartedAt);
            }

            string token = IssueLifecycleStepTokens.ToToken(step);
            yield return new IssueMetric(
                IssueMetricIds.TimeInStepP50(token),
                NearestRank(seconds, 50),
                seconds.Count,
                evidence.NewestFirst);
            yield return new IssueMetric(
                IssueMetricIds.TimeInStepP90(token),
                NearestRank(seconds, 90),
                seconds.Count,
                evidence.NewestFirst);
        }
    }

    private static decimal? NearestRank(List<decimal> sorted, int percentile) =>
        sorted.Count == 0 ? null : sorted[(int)Math.Ceiling(percentile / 100m * sorted.Count) - 1];

    private static IEnumerable<IssueMetric> Interventions(List<IssueStepTransition> rows)
    {
        int known = rows.Count(row => row.Actor is not null);
        int unknown = rows.Count - known;
        List<IssueStepTransition> operatorRows = [.. rows.Where(row => row.Actor == TransitionActor.Operator)];

        // With no row recording its actor there is nothing to count, so the figure is unknown rather than zero.
        decimal? Count(int count) => known == 0 && unknown > 0 ? null : count;

        Evidence all = new();
        foreach (IssueStepTransition row in operatorRows)
        {
            all.Add(row.IssueId, row.EnteredAt);
        }

        yield return new IssueMetric(
            IssueMetricIds.OperatorInterventions,
            Count(all.Occurrences),
            known,
            all.NewestFirst,
            unknownCount: unknown);

        foreach (IGrouping<string, IssueStepTransition> group in operatorRows.GroupBy(row => row.State).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            Evidence evidence = new();
            foreach (IssueStepTransition row in group)
            {
                evidence.Add(row.IssueId, row.EnteredAt);
            }

            yield return new IssueMetric(
                IssueMetricIds.OperatorInterventionsByState(group.Key),
                Count(evidence.Occurrences),
                known,
                evidence.NewestFirst,
                unknownCount: unknown);
        }
    }

    private static IEnumerable<IssueMetric> FlakyChecks(IReadOnlyList<IssueLog> logs, MonitoredRepositoryId? repositoryId)
    {
        int rerun = 0;
        Evidence flaky = new();

        foreach (IssueLog log in logs)
        {
            IssueStepTransition? pendingRerun = null;
            IssueStepTransition? flakyPass = null;

            foreach (IssueStepTransition row in log.Rows)
            {
                if (row.State == DeclaredTransitionCauses.ChecksPendingState && row.Cause == ChecksPendingReason.ChecksRerunDiscriminator)
                {
                    pendingRerun = row;
                }
                else if (pendingRerun is not null && IsRevision(row))
                {
                    pendingRerun = null;
                }
                else if (pendingRerun is not null && row.Cause == DeclaredTransitionCauses.PassedCause)
                {
                    flakyPass = row;
                    pendingRerun = null;
                }
            }

            if (log.Rows.Any(row => row.Cause == ChecksPendingReason.ChecksRerunDiscriminator))
            {
                rerun++;
            }

            if (flakyPass is not null)
            {
                flaky.Add(log.IssueId, flakyPass.EnteredAt);
            }
        }

        yield return new IssueMetric(IssueMetricIds.FlakyChecks, flaky.Issues, rerun, flaky.NewestFirst, repositoryId);
    }

    private static bool IsAfterRun(IssueStepTransition row) =>
        row.State == DeclaredTransitionCauses.ChecksPendingState && row.Cause == ChecksPendingReason.AfterRunDiscriminator;

    private static IEnumerable<IssueMetric> DetectionToClaim(
        IReadOnlyList<IssueStepTransition> firstClaims,
        Dictionary<IssueId, Issue> issuesById,
        DateTimeOffset? logStart)
    {
        List<(IssueId IssueId, DateTimeOffset At, decimal Seconds)> counted = [];
        int unknown = 0;

        foreach (IssueStepTransition claim in firstClaims)
        {
            if (!issuesById.TryGetValue(claim.IssueId, out Issue? issue) || logStart is null || issue.DetectedAt < logStart)
            {
                unknown++;
                continue;
            }

            counted.Add((claim.IssueId, claim.EnteredAt, (decimal)(claim.EnteredAt - issue.DetectedAt).TotalSeconds));
        }

        List<decimal> seconds = [.. counted.Select(entry => entry.Seconds).Order()];
        Evidence evidence = new();
        foreach ((IssueId issueId, DateTimeOffset at, _) in counted)
        {
            evidence.Add(issueId, at);
        }

        yield return new IssueMetric(IssueMetricIds.DetectionToClaimP50, NearestRank(seconds, 50), seconds.Count, evidence.NewestFirst, unknownCount: unknown);
        yield return new IssueMetric(IssueMetricIds.DetectionToClaimP90, NearestRank(seconds, 90), seconds.Count, evidence.NewestFirst, unknownCount: unknown);
    }

    private static List<Push> PushesInWindow(
        IReadOnlyList<IssueStepTransition> logRows,
        Dictionary<IssueId, Issue> issuesById,
        DateTimeOffset from)
    {
        List<Push> pushes = [];

        foreach (IGrouping<IssueId, IssueStepTransition> group in logRows.GroupBy(row => row.IssueId))
        {
            List<IssueStepTransition> log = [.. group];
            MonitoredRepositoryId? repositoryId = issuesById.TryGetValue(group.Key, out Issue? issue) ? issue.MonitoredRepositoryId : null;

            for (int i = 0; i < log.Count; i++)
            {
                if (!IsAfterRun(log[i]) || log[i].EnteredAt < from)
                {
                    continue;
                }

                pushes.Add(new Push(group.Key, repositoryId, log[i].Round, log[i].EnteredAt, RunKindBefore(log, i), PushOutcomeAt(log, i)));
            }
        }

        return pushes;
    }

    /// <summary>The run behind a push: the newest earlier claim row, over the issue's whole log; null when none or it records no cause.</summary>
    private static string? RunKindBefore(List<IssueStepTransition> log, int pushIndex)
    {
        for (int i = pushIndex - 1; i >= 0; i--)
        {
            if (log[i].State == "in_progress")
            {
                return FreshRunKind;
            }

            if (log[i].State == "revision_in_progress")
            {
                return log[i].Cause;
            }
        }

        return null;
    }

    private static PushOutcome PushOutcomeAt(List<IssueStepTransition> log, int pushIndex)
    {
        if (pushIndex + 1 >= log.Count)
        {
            return PushOutcome.Pending;
        }

        IssueStepTransition next = log[pushIndex + 1];

        if (next.State == ReviewQueuedState)
        {
            return next.Cause switch
            {
                DeclaredTransitionCauses.PassedCause => PushOutcome.Pass,
                "none_detected" => PushOutcome.Excluded,
                _ => PushOutcome.Unknown,
            };
        }

        if (next.State == "revision_queued" && next.Cause == "failed_checks")
        {
            return PushOutcome.Fail;
        }

        if (next.State != ReviewState || next.Cause != StillFailingCause)
        {
            return PushOutcome.Unknown;
        }

        // A red read that passes on rerun with no revision between is a pass; the flaky figure counts it separately.
        bool rerun = false;
        for (int i = pushIndex + 2; i < log.Count; i++)
        {
            IssueStepTransition row = log[i];
            if (DeclaredTransitionCauses.RevisionStates.Contains(row.State))
            {
                return PushOutcome.Fail;
            }

            if (row.State == DeclaredTransitionCauses.ChecksPendingState)
            {
                if (row.Cause != ChecksPendingReason.ChecksRerunDiscriminator)
                {
                    return PushOutcome.Fail;
                }

                rerun = true;
            }
            else if (rerun && row.Cause == DeclaredTransitionCauses.PassedCause)
            {
                return PushOutcome.Pass;
            }
        }

        return PushOutcome.Fail;
    }

    private static IEnumerable<IssueMetric> ChecksPass(IReadOnlyList<Push> pushes)
    {
        yield return FirstPushFigure(pushes, null);
        foreach (MonitoredRepositoryId repositoryId in pushes.Where(p => p.RepositoryId is not null).Select(p => p.RepositoryId!.Value).Distinct())
        {
            yield return FirstPushFigure([.. pushes.Where(p => p.RepositoryId == repositoryId)], repositoryId);
        }

        IEnumerable<string> kinds = DeclaredTransitionCauses.RevisionTriggerKinds
            .Prepend(FreshRunKind)
            .Concat(pushes.Where(p => p.Kind is not null).Select(p => p.Kind!))
            .Distinct(StringComparer.Ordinal);
        int unknownKind = pushes.Count(p => p.Kind is null && p.Outcome is not (PushOutcome.Pending or PushOutcome.Excluded));

        foreach (string kind in kinds)
        {
            List<Push> ofKind = [.. pushes.Where(p => p.Kind == kind)];
            yield return PassFigure(
                IssueMetricIds.ChecksPassByRunKind(kind),
                ofKind,
                null,
                unknownKind + ofKind.Count(p => p.Outcome == PushOutcome.Unknown));
        }
    }

    private static IssueMetric FirstPushFigure(IReadOnlyList<Push> scope, MonitoredRepositoryId? repositoryId)
    {
        List<Push> first = [.. scope.Where(p => p.Round == 1 && p.Kind is null or FreshRunKind)];
        int unknown = first.Count(p => p.Kind is null && p.Outcome is not (PushOutcome.Pending or PushOutcome.Excluded))
            + first.Count(p => p.Kind is not null && p.Outcome == PushOutcome.Unknown);
        return PassFigure(IssueMetricIds.ChecksPassFirstPush, [.. first.Where(p => p.Kind is not null)], repositoryId, unknown);
    }

    private static IssueMetric PassFigure(
        IssueMetricDefinition definition,
        IReadOnlyList<Push> pushes,
        MonitoredRepositoryId? repositoryId,
        int unknown)
    {
        Evidence passes = new();
        Evidence decided = new();
        foreach (Push push in pushes.Where(p => p.Outcome is PushOutcome.Pass or PushOutcome.Fail))
        {
            decided.Add(push.IssueId, push.At);
            if (push.Outcome == PushOutcome.Pass)
            {
                passes.Add(push.IssueId, push.At);
            }
        }

        return new IssueMetric(definition, passes.Occurrences, decided.Occurrences, decided.NewestFirst, repositoryId, unknown);
    }

    private static IEnumerable<IssueMetric> OutsideCommits(
        IReadOnlyList<IssueStepTransition> logRows,
        HashSet<IssueId> pushedIssueIds,
        Dictionary<IssueId, Issue> issuesById,
        DateTimeOffset from)
    {
        List<(IssueId IssueId, MonitoredRepositoryId? RepositoryId, bool Seen, bool Unknown, DateTimeOffset At)> issues = [];

        foreach (IGrouping<IssueId, IssueStepTransition> group in logRows.GroupBy(row => row.IssueId))
        {
            if (!pushedIssueIds.Contains(group.Key))
            {
                continue;
            }

            List<IssueStepTransition> inWindow = [.. group.Where(row => row.EnteredAt >= from)];
            List<IssueStepTransition> seen =
            [
                .. inWindow.Where(row =>
                    (row.State == DeclaredTransitionCauses.ChecksPendingState && row.Cause == ChecksPendingReason.HeadMovedDiscriminator)
                    || (row.State == BranchDivergedState && row.Cause is not null && row.Cause != BranchDivergenceReasonTokens.ForcePushProtected)),
            ];
            bool unknown = seen.Count == 0 && inWindow.Any(row => row.State == BranchDivergedState && row.Cause is null);
            MonitoredRepositoryId? repositoryId = issuesById.TryGetValue(group.Key, out Issue? issue) ? issue.MonitoredRepositoryId : null;
            issues.Add((group.Key, repositoryId, seen.Count > 0, unknown, seen.Count > 0 ? seen.Max(row => row.EnteredAt) : default));
        }

        yield return OutsideFigure(issues.Select(i => (i.IssueId, i.Seen, i.Unknown, i.At)), null);
        foreach (MonitoredRepositoryId repositoryId in issues.Where(i => i.RepositoryId is not null).Select(i => i.RepositoryId!.Value).Distinct())
        {
            yield return OutsideFigure(
                issues.Where(i => i.RepositoryId == repositoryId).Select(i => (i.IssueId, i.Seen, i.Unknown, i.At)),
                repositoryId);
        }
    }

    private static IssueMetric OutsideFigure(
        IEnumerable<(IssueId IssueId, bool Seen, bool Unknown, DateTimeOffset At)> issues,
        MonitoredRepositoryId? repositoryId)
    {
        List<(IssueId IssueId, bool Seen, bool Unknown, DateTimeOffset At)> list = [.. issues];
        Evidence evidence = new();
        foreach ((IssueId issueId, bool seen, _, DateTimeOffset at) in list)
        {
            if (seen)
            {
                evidence.Add(issueId, at);
            }
        }

        return new IssueMetric(
            IssueMetricIds.OutsideCommits,
            evidence.Issues,
            list.Count,
            evidence.NewestFirst,
            repositoryId,
            list.Count(i => i.Unknown));
    }

    private enum PushOutcome
    {
        Pass,
        Fail,
        Excluded,
        Unknown,
        Pending,
    }

    private sealed record Push(
        IssueId IssueId,
        MonitoredRepositoryId? RepositoryId,
        int Round,
        DateTimeOffset At,
        string? Kind,
        PushOutcome Outcome);

    private static bool IsRevision(IssueStepTransition row) =>
        DeclaredTransitionCauses.IsRevisionTrigger(row.Cause) || DeclaredTransitionCauses.RevisionStates.Contains(row.State);

    private static IssueNeverUsedTokens NeverUsed(
        IssueMetricDefinition definition,
        IReadOnlyList<string> declared,
        IEnumerable<string> used)
    {
        HashSet<string> usedTokens = new(used, StringComparer.Ordinal);
        return new IssueNeverUsedTokens(definition, [.. declared.Where(token => !usedTokens.Contains(token))], declared.Count);
    }

    private static IssueNeverUsedTokens UsedOnlyBeforeWindow(
        IssueMetricDefinition definition,
        IReadOnlyList<string> declared,
        IEnumerable<string> usedBefore,
        IEnumerable<string> usedInWindow)
    {
        HashSet<string> before = new(usedBefore, StringComparer.Ordinal);
        HashSet<string> inWindow = new(usedInWindow, StringComparer.Ordinal);
        return new IssueNeverUsedTokens(
            definition,
            [.. declared.Where(token => before.Contains(token) && !inWindow.Contains(token))],
            declared.Count);
    }

    private static Evidence EvidenceOf(IEnumerable<IssueLog> logs)
    {
        Evidence evidence = new();
        foreach (IssueLog log in logs)
        {
            evidence.Add(log.IssueId, log.Rows[^1].EnteredAt);
        }

        return evidence;
    }

    private static bool InWindow(DateTimeOffset at, DateTimeOffset from, DateTimeOffset to) => at >= from && at < to;

    /// <summary>One issue's rows in the window in entry order, never empty.</summary>
    private sealed record IssueLog(IssueId IssueId, MonitoredRepositoryId? RepositoryId, IReadOnlyList<IssueStepTransition> Rows);

    private sealed record StateCause(string State, string Cause);

    private sealed record Stay(IssueId IssueId, DateTimeOffset StartedAt, decimal Seconds);

    /// <summary>The occurrences behind a figure, and its issues ordered by their latest occurrence.</summary>
    private sealed class Evidence
    {
        private readonly Dictionary<IssueId, DateTimeOffset> _latestByIssue = [];

        public int Occurrences { get; private set; }

        public int Issues => _latestByIssue.Count;

        public IReadOnlyList<IssueId> NewestFirst =>
            [.. _latestByIssue.OrderByDescending(entry => entry.Value).Select(entry => entry.Key)];

        public void Add(IssueId issueId, DateTimeOffset at)
        {
            Occurrences++;
            if (!_latestByIssue.TryGetValue(issueId, out DateTimeOffset latest) || at > latest)
            {
                _latestByIssue[issueId] = at;
            }
        }
    }
}
