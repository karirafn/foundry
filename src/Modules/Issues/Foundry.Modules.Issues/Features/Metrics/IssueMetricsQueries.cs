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

        List<IssueMetric> metrics =
        [
            .. Scoped(logs, (scope, repositoryId) => Revisions(scope, roundStartSequences, repositoryId)),
            .. Scoped(logs, Rounds),
            .. Questions(issues, logs.Count, from, to),
            .. Demand(issues, rows, issuesById, logs.Count, from, to),
            .. TimeInStep(logs),
            .. Interventions(rows),
            .. Scoped(logs, FlakyChecks),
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
