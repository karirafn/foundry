using System.Collections.Frozen;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.Metrics;
using Foundry.Modules.Issues.Features.StateChanges;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

namespace Foundry.Modules.Issues.Features.Timeline;

/// <summary>One entry of the step transition log, as the Timeline reads it.</summary>
internal sealed record TimelineTransition(
    string State,
    int Round,
    DateTimeOffset EnteredAt,
    string? Cause,
    WorkerRunId? WorkerRunId,
    TransitionActor? Actor)
{
    public static TimelineTransition From(IssueStepTransition transition) =>
        new(
            transition.State,
            transition.Round,
            transition.EnteredAt,
            transition.Cause,
            transition.WorkerRunId,
            transition.Actor);
}

/// <summary>
/// Folds an issue's step transition log, worker runs and clarification log into its <see cref="IssueTimeline"/>.
/// Every state and cause token passes through unchanged, so a token this code does not know never drops an entry.
/// </summary>
internal static class IssueTimelineComposer
{
    private const string DetectedState = "detected";
    private const string AwaitingInputState = "awaiting_input";
    private const string TriageRole = "triage";
    private const string ReviewFeedbackCause = "review_feedback";
    private const int UnrecordedGroup = -1;

    private static readonly FrozenDictionary<string, TimeBucket> BucketByState = IssueStateRegistry.Active
        .Concat(IssueStateRegistry.Resolved)
        .ToFrozenDictionary(
            state => state,
            state => ((Issue)Activator.CreateInstance(IssueStateRegistry.GetEntityType(state)!, nonPublic: true)!).TimeBucket,
            StringComparer.Ordinal);

    private static readonly FrozenSet<string> DeclaredCauses = DeclaredTransitionCauses.CausesByState.Values
        .SelectMany(causes => causes)
        .ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// The window to read Foundry downtime for: from the first to the last transition, only when the log covers the
    /// issue's whole life and spans some time, since only then are bucket sums served.
    /// </summary>
    public static (DateTimeOffset From, DateTimeOffset To)? DowntimeWindow(IReadOnlyList<TimelineTransition> log) =>
        CoversWholeLife(log) && log[^1].EnteredAt > log[0].EnteredAt ? (log[0].EnteredAt, log[^1].EnteredAt) : null;

    public static IssueTimeline Compose(
        IReadOnlyList<TimelineTransition> log,
        IReadOnlyList<IssueRunSummary> runs,
        IReadOnlyList<Clarification> clarifications,
        Func<InputPart, InputPartDetails> renderInput,
        Guid? focusRunId,
        DowntimeHistory? downtime)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(clarifications);
        ArgumentNullException.ThrowIfNull(renderInput);

        List<RoundGroup> groups = GroupRounds(log);
        int[] groupOfTransition = new int[log.Count];
        for (int g = 0; g < groups.Count; g++)
        {
            for (int i = groups[g].FirstIndex; i <= groups[g].LastIndex; i++)
            {
                groupOfTransition[i] = g;
            }
        }

        int GroupAt(DateTimeOffset at)
        {
            if (groups.Count == 0 || at < log[0].EnteredAt)
            {
                return UnrecordedGroup;
            }

            return groups.FindLastIndex(group => log[group.FirstIndex].EnteredAt <= at);
        }

        List<Placed> placed = [];
        Dictionary<WorkerRunId, List<ClarificationDecisionDetails>> decisionsByRun = [];
        HashSet<int> claimedTransitions = [];

        foreach (Clarification round in clarifications)
        {
            PlaceClarification(round);
        }

        foreach (IssueRunSummary run in runs)
        {
            int index = FindIndex(log, transition => transition.WorkerRunId == run.WorkerRunId);
            int group = index >= 0 ? groupOfTransition[index] : GroupAt(run.CreatedAt);
            placed.Add(new Placed(group, run.CreatedAt, Rank: 0, RunEntry(run, decisionsByRun)));
        }

        PlaceSteps();
        PlaceTransitionsByPeople();

        return new IssueTimeline(
            BuildRounds(log, groups, placed),
            log.Count > 0 ? log[0].EnteredAt : null,
            SumBuckets(log, downtime),
            focusRunId);

        void PlaceClarification(Clarification round)
        {
            switch (round)
            {
                case Clarification.Asked asked:
                    PlaceAsked(asked);
                    break;
                case Clarification.Decided decided:
                    if (NewestTriageRunAtOrBefore(decided.DecidedAt) is { } decidedBy)
                    {
                        AttachDecisions(decidedBy, decided.Decisions);
                    }
                    else
                    {
                        placed.Add(new Placed(
                            GroupAt(decided.DecidedAt),
                            decided.DecidedAt,
                            Rank: 2,
                            PersonEntry(decided.DecidedAt, TimelineEntry.Person.DecidedAction, decisions: Decisions(decided.Decisions))));
                    }

                    break;
                case Clarification.Requested requested:
                    int consumedBy = ClaimTransition(requested.ReceivedAt, i => log[i].Cause == ReviewFeedbackCause);
                    placed.Add(new Placed(
                        consumedBy >= 0 ? groupOfTransition[consumedBy] : GroupAt(requested.ReceivedAt),
                        requested.ReceivedAt,
                        Rank: 2,
                        PersonEntry(
                            requested.ReceivedAt,
                            TimelineEntry.Person.FeedbackAction,
                            feedback: new ClarificationFeedbackDetails(
                                [.. requested.Comments.Select(comment => new ReviewCommentDetails(comment.Body, comment.FilePath, comment.Line))],
                                requested.OmittedCommentCount))));
                    break;
                default:
                    break;
            }
        }

        void PlaceAsked(Clarification.Asked asked)
        {
            WorkerRunId? askedBy = asked.AskedByRunId is { } runId && runs.Any(run => run.WorkerRunId == runId)
                ? runId
                : NewestTriageRunAtOrBefore(asked.AskedAt);
            IReadOnlyList<ClarificationDecisionDetails> ownDecisions = [];
            if (askedBy is { } attachTo)
            {
                AttachDecisions(attachTo, asked.Decisions);
            }
            else
            {
                ownDecisions = Decisions(asked.Decisions);
            }

            if (!asked.IsOpen)
            {
                ClaimTransition(asked.AskedAt, i => i > 0 && log[i - 1].State == AwaitingInputState);
            }

            TimelineQuestionRound question = new(
                asked.Questions,
                asked.AskedAt,
                asked.AnsweredAt,
                asked.Input is null ? null : [.. asked.Input.Parts.Select(renderInput)]);

            // An unanswered question is what the round waits on, so it closes the round whatever came after it.
            placed.Add(new Placed(
                GroupAt(asked.AskedAt),
                asked.IsOpen ? DateTimeOffset.MaxValue : asked.AskedAt,
                Rank: 2,
                PersonEntry(asked.AskedAt, TimelineEntry.Person.QuestionAction, question: question, decisions: ownDecisions)));
        }

        WorkerRunId? NewestTriageRunAtOrBefore(DateTimeOffset at) =>
            runs.LastOrDefault(run => run.Role == TriageRole && run.CreatedAt <= at)?.WorkerRunId;

        void AttachDecisions(WorkerRunId runId, IReadOnlyList<TriageDecision> decisions)
        {
            if (!decisionsByRun.TryGetValue(runId, out List<ClarificationDecisionDetails>? attached))
            {
                attached = [];
                decisionsByRun[runId] = attached;
            }

            attached.AddRange(Decisions(decisions));
        }

        // The first transition a person caused at or after the clarification that the clarification itself shows.
        int ClaimTransition(DateTimeOffset notBefore, Func<int, bool> matches)
        {
            for (int i = 0; i < log.Count; i++)
            {
                if (IsByPerson(log[i]) && log[i].EnteredAt >= notBefore && !claimedTransitions.Contains(i) && matches(i))
                {
                    claimedTransitions.Add(i);
                    return i;
                }
            }

            return -1;
        }

        void PlaceSteps()
        {
            List<int> fold = [];
            for (int i = 0; i < log.Count; i++)
            {
                bool brokenByRun = fold.Count > 0 && runs.Any(run => run.CreatedAt > log[fold[^1]].EnteredAt && run.CreatedAt <= log[i].EnteredAt);
                if (fold.Count > 0 && (brokenByRun || groupOfTransition[fold[0]] != groupOfTransition[i] || BucketOf(log[fold[0]]) != BucketOf(log[i])))
                {
                    Flush(fold);
                }

                if (IsCodeStep(log[i]))
                {
                    fold.Add(i);
                }
                else
                {
                    Flush(fold);
                }
            }

            Flush(fold);
        }

        void Flush(List<int> fold)
        {
            if (fold.Count == 0)
            {
                return;
            }

            DateTimeOffset startedAt = log[fold[0]].EnteredAt;
            DateTimeOffset? endedAt = fold[^1] + 1 < log.Count ? log[fold[^1] + 1].EnteredAt : null;
            TimelineEntry.Steps steps = new(
                startedAt,
                endedAt,
                endedAt is { } end ? (long)(end - startedAt).TotalMilliseconds : null,
                BucketOf(log[fold[0]]) is { } bucket ? TimeBucketTokens.ToToken(bucket) : null,
                FoldLoops([.. fold.Select(i => new TimelineStep(log[i].State, log[i].Cause))]));
            placed.Add(new Placed(groupOfTransition[fold[0]], startedAt, Rank: 1, steps));
            fold.Clear();
        }

        void PlaceTransitionsByPeople()
        {
            for (int i = 0; i < log.Count; i++)
            {
                if (IsByPerson(log[i]) && !claimedTransitions.Contains(i))
                {
                    placed.Add(new Placed(
                        groupOfTransition[i],
                        log[i].EnteredAt,
                        Rank: 2,
                        PersonEntry(
                            log[i].EnteredAt,
                            TimelineEntry.Person.TransitionAction,
                            actor: TransitionActorTokens.ToToken(log[i].Actor!.Value),
                            state: log[i].State,
                            cause: log[i].Cause)));
                }
            }
        }
    }

    private static TimeBucket? BucketOf(TimelineTransition transition) =>
        BucketByState.TryGetValue(transition.State, out TimeBucket bucket) ? bucket : null;

    private static bool CoversWholeLife(IReadOnlyList<TimelineTransition> log) => log.Count > 0 && log[0].State == DetectedState;

    private static bool IsByPerson(TimelineTransition transition) =>
        transition.Actor is TransitionActor.Person or TransitionActor.Operator;

    // A run's own states show as its run entry, and a question's wait as the question entry.
    private static bool IsCodeStep(TimelineTransition transition) =>
        !IsByPerson(transition)
        && transition.State != AwaitingInputState
        && !(BucketByState.TryGetValue(transition.State, out TimeBucket bucket) && bucket == TimeBucket.ClaudeWorking);

    private static int FindIndex(IReadOnlyList<TimelineTransition> log, Func<TimelineTransition, bool> predicate)
    {
        for (int i = 0; i < log.Count; i++)
        {
            if (predicate(log[i]))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Groups the steps into loops: at each position the stretch that repeats back to back over the most steps is
    /// given once with its count, and steps that do not repeat are kept together as one loop of count 1.
    /// </summary>
    internal static IReadOnlyList<TimelineStepLoop> FoldLoops(IReadOnlyList<TimelineStep> steps)
    {
        List<TimelineStepLoop> loops = [];
        List<TimelineStep> single = [];
        int position = 0;
        while (position < steps.Count)
        {
            (int period, int count) = LongestRepeat(steps, position);
            if (count < 2)
            {
                single.Add(steps[position]);
                position++;
                continue;
            }

            if (single.Count > 0)
            {
                loops.Add(new TimelineStepLoop([.. single], 1));
                single.Clear();
            }

            loops.Add(new TimelineStepLoop([.. steps.Skip(position).Take(period)], count));
            position += period * count;
        }

        if (single.Count > 0)
        {
            loops.Add(new TimelineStepLoop([.. single], 1));
        }

        return loops;
    }

    private static (int Period, int Count) LongestRepeat(IReadOnlyList<TimelineStep> steps, int start)
    {
        (int Period, int Count) best = (1, 1);
        for (int period = 1; start + (2 * period) <= steps.Count; period++)
        {
            int count = 1;
            while (start + ((count + 1) * period) <= steps.Count && Repeats(steps, start, start + (count * period), period))
            {
                count++;
            }

            if (count >= 2 && period * count > best.Period * best.Count)
            {
                best = (period, count);
            }
        }

        return best;
    }

    private static bool Repeats(IReadOnlyList<TimelineStep> steps, int first, int second, int length)
    {
        for (int offset = 0; offset < length; offset++)
        {
            if (steps[first + offset] != steps[second + offset])
            {
                return false;
            }
        }

        return true;
    }

    private static List<RoundGroup> GroupRounds(IReadOnlyList<TimelineTransition> log)
    {
        List<RoundGroup> groups = [];
        for (int i = 0; i < log.Count; i++)
        {
            if (groups.Count > 0 && groups[^1].Number == log[i].Round)
            {
                groups[^1] = groups[^1] with { LastIndex = i };
            }
            else
            {
                groups.Add(new RoundGroup(log[i].Round, i, i));
            }
        }

        return groups;
    }

    private static List<TimelineRound> BuildRounds(
        IReadOnlyList<TimelineTransition> log,
        List<RoundGroup> groups,
        List<Placed> placed)
    {
        List<TimelineRound> rounds = [];

        List<TimelineEntry> unrecorded = Ordered(placed, UnrecordedGroup);
        if (unrecorded.Count > 0)
        {
            rounds.Add(Round(
                number: null,
                cause: null,
                startedAt: placed.Where(item => item.Group == UnrecordedGroup).Min(item => item.SortAt),
                endedAt: log.Count > 0 ? log[0].EnteredAt : null,
                current: groups.Count == 0,
                unrecorded: true,
                unrecorded));
        }

        for (int g = 0; g < groups.Count; g++)
        {
            RoundGroup group = groups[g];
            bool current = g == groups.Count - 1;
            rounds.Add(Round(
                group.Number,
                RoundCause(log, group),
                log[group.FirstIndex].EnteredAt,
                current ? null : log[groups[g + 1].FirstIndex].EnteredAt,
                current,
                unrecorded: false,
                Ordered(placed, g)));
        }

        rounds.Reverse();
        return rounds;
    }

    private static TimelineRound Round(
        int? number,
        string? cause,
        DateTimeOffset startedAt,
        DateTimeOffset? endedAt,
        bool current,
        bool unrecorded,
        List<TimelineEntry> entries)
    {
        List<TimelineEntry.Run> runs = [.. entries.OfType<TimelineEntry.Run>()];
        return new TimelineRound(
            number,
            cause,
            startedAt,
            endedAt,
            runs.Count,
            runs.Sum(run => run.TotalCostUsd ?? 0m),
            current,
            unrecorded,
            entries);
    }

    private static List<TimelineEntry> Ordered(List<Placed> placed, int group) =>
        [.. placed
            .Where(item => item.Group == group)
            .OrderBy(item => item.SortAt)
            .ThenBy(item => item.Rank)
            .Select(item => item.Entry)];

    /// <summary>
    /// Round 1 is a first run. A later round began with the first revision trigger it logged; a cause no state declares
    /// comes from a newer backend and is passed through as the trigger.
    /// </summary>
    private static string? RoundCause(IReadOnlyList<TimelineTransition> log, RoundGroup group)
    {
        if (group.Number == 1)
        {
            return TimelineRound.FirstRunCause;
        }

        for (int i = group.FirstIndex; i <= group.LastIndex; i++)
        {
            if (DeclaredTransitionCauses.IsRevisionTrigger(log[i].Cause)
                || (log[i].Cause is { } cause && !DeclaredCauses.Contains(cause)))
            {
                return log[i].Cause;
            }
        }

        return null;
    }

    /// <summary>
    /// Each interval from one transition to the next counts toward its state's bucket, less the Foundry downtime inside
    /// it; the state the issue is still in is not summed. Withheld unless the log covers the issue's whole life.
    /// </summary>
    private static TimelineTimeBuckets? SumBuckets(IReadOnlyList<TimelineTransition> log, DowntimeHistory? downtime)
    {
        if (!CoversWholeLife(log))
        {
            return null;
        }

        Dictionary<TimeBucket, long> sums = [];
        long excluded = 0;
        for (int i = 0; i + 1 < log.Count; i++)
        {
            DateTimeOffset from = log[i].EnteredAt;
            DateTimeOffset to = log[i + 1].EnteredAt;
            if (to <= from || !BucketByState.TryGetValue(log[i].State, out TimeBucket bucket))
            {
                continue;
            }

            long down = DowntimeWithin(from, to, downtime);
            excluded += down;
            sums[bucket] = sums.GetValueOrDefault(bucket) + (long)(to - from).TotalMilliseconds - down;
        }

        return new TimelineTimeBuckets(
            sums.GetValueOrDefault(TimeBucket.ClaudeWorking),
            sums.GetValueOrDefault(TimeBucket.FoundryCode),
            sums.GetValueOrDefault(TimeBucket.Waiting),
            sums.GetValueOrDefault(TimeBucket.You),
            excluded);
    }

    private static long DowntimeWithin(DateTimeOffset from, DateTimeOffset to, DowntimeHistory? downtime)
    {
        if (downtime is null)
        {
            return 0;
        }

        long total = 0;
        foreach (DowntimeInterval interval in downtime.Intervals)
        {
            // Time before the first recorded Host Session is unknown, not downtime.
            DateTimeOffset start = Max(Max(interval.StartedAt, from), downtime.SessionsRecordedSince);
            DateTimeOffset end = interval.EndedAt < to ? interval.EndedAt : to;
            if (end > start)
            {
                total += (long)(end - start).TotalMilliseconds;
            }
        }

        return total;
    }

    private static DateTimeOffset Max(DateTimeOffset left, DateTimeOffset right) => left > right ? left : right;

    private static TimelineEntry.Run RunEntry(
        IssueRunSummary run,
        Dictionary<WorkerRunId, List<ClarificationDecisionDetails>> decisionsByRun) =>
        new(
            run.WorkerRunId.Value,
            run.Role,
            run.Kind,
            run.State,
            run.CreatedAt,
            run.StartedAt,
            run.EndedAt,
            run.DurationMs,
            run.TotalCostUsd,
            run.InputTokens,
            run.OutputTokens,
            run.Model,
            run.Effort,
            run.FailureCategory,
            run.HasStoredLog,
            CarriedOver: run.CarriedFromRunId is not null,
            run.CarriedFromRunId?.Value,
            decisionsByRun.TryGetValue(run.WorkerRunId, out List<ClarificationDecisionDetails>? decisions) ? decisions : []);

    private static TimelineEntry.Person PersonEntry(
        DateTimeOffset at,
        string action,
        string? actor = null,
        string? state = null,
        string? cause = null,
        TimelineQuestionRound? question = null,
        ClarificationFeedbackDetails? feedback = null,
        IReadOnlyList<ClarificationDecisionDetails>? decisions = null) =>
        new(at, action, actor, state, cause, question, feedback, decisions ?? []);

    private static List<ClarificationDecisionDetails> Decisions(IReadOnlyList<TriageDecision> decisions) =>
        ClarificationMapping.BuildDecisionDetails(decisions);

    private sealed record RoundGroup(int Number, int FirstIndex, int LastIndex);

    // Rank orders entries at the same instant: the run that caused a transition before the steps it led to.
    private sealed record Placed(int Group, DateTimeOffset SortAt, int Rank, TimelineEntry Entry);
}
