using System.Text.Json.Serialization;

using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// An issue's history, folded by the server into rounds and entries (ADR 0121). <paramref name="Rounds"/> are newest
/// first. <paramref name="RecordedSince"/> is when the issue's step transition log begins, <see langword="null"/> when it
/// has no entries. <paramref name="TimeBuckets"/> is <see langword="null"/> unless the log covers the issue's whole life.
/// <paramref name="FocusRunId"/> is the run the issue's current state refers to: its review run while in review.
/// </summary>
public sealed record IssueTimeline(
    IReadOnlyList<TimelineRound> Rounds,
    DateTimeOffset? RecordedSince,
    TimelineTimeBuckets? TimeBuckets,
    Guid? FocusRunId);

/// <summary>
/// One round of an issue's work, its <paramref name="Entries"/> oldest first. <paramref name="Number"/> and
/// <paramref name="Cause"/> are <see langword="null"/> on an <paramref name="Unrecorded"/> round, which holds the runs
/// from before the log began. <paramref name="Cause"/> is <c>first_run</c> for round 1, else the revision trigger that
/// began the round, passed through unchanged, or <see langword="null"/> when none is logged. <paramref name="EndedAt"/>
/// is <see langword="null"/> for the <paramref name="Current"/> round.
/// </summary>
public sealed record TimelineRound(
    int? Number,
    string? Cause,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    int RunCount,
    decimal TotalCostUsd,
    bool Current,
    bool Unrecorded,
    IReadOnlyList<TimelineEntry> Entries)
{
    public const string FirstRunCause = "first_run";

    public bool Equals(TimelineRound? other) =>
        other is not null
        && Number == other.Number
        && Cause == other.Cause
        && StartedAt == other.StartedAt
        && EndedAt == other.EndedAt
        && RunCount == other.RunCount
        && TotalCostUsd == other.TotalCostUsd
        && Current == other.Current
        && Unrecorded == other.Unrecorded
        && Entries.SequenceEqual(other.Entries);

    public override int GetHashCode() => HashCode.Combine(Number, StartedAt, Entries.Count);
}

/// <summary>
/// Milliseconds of the issue's life per <c>TimeBucket</c>, each interval of the log counted toward the bucket its
/// state declares, with Foundry downtime subtracted; <paramref name="DowntimeExcludedMs"/> is what was subtracted.
/// </summary>
public sealed record TimelineTimeBuckets(
    long ClaudeWorking,
    long FoundryCode,
    long Waiting,
    long You,
    long DowntimeExcludedMs);

/// <summary>One entry of a <see cref="TimelineRound"/>: a worker run, a fold of code steps, or a person's action.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Run), typeDiscriminator: "run")]
[JsonDerivedType(typeof(Steps), typeDiscriminator: "steps")]
[JsonDerivedType(typeof(Person), typeDiscriminator: "person")]
public abstract record TimelineEntry
{
    private TimelineEntry() { }

    /// <summary>
    /// One worker run, with the fields of its <c>IssueRunSummary</c>. <paramref name="RunKind"/> is the run's kind.
    /// <paramref name="CarriedOver"/> marks a review that carried an earlier approval to an unchanged patch, and
    /// <paramref name="CarriedFromRunId"/> names that review. <paramref name="Decisions"/> are the details a triage run
    /// settled itself.
    /// </summary>
    public sealed record Run(
        Guid WorkerRunId,
        string Role,
        string? RunKind,
        string State,
        DateTimeOffset CreatedAt,
        DateTimeOffset? StartedAt,
        DateTimeOffset? EndedAt,
        long? DurationMs,
        decimal? TotalCostUsd,
        long? InputTokens,
        int? OutputTokens,
        string? Model,
        string? Effort,
        string? FailureCategory,
        bool HasStoredLog,
        bool CarriedOver,
        Guid? CarriedFromRunId,
        IReadOnlyList<ClarificationDecisionDetails> Decisions) : TimelineEntry
    {
        public bool Equals(Run? other) =>
            other is not null
            && WorkerRunId == other.WorkerRunId
            && Role == other.Role
            && RunKind == other.RunKind
            && State == other.State
            && CreatedAt == other.CreatedAt
            && StartedAt == other.StartedAt
            && EndedAt == other.EndedAt
            && DurationMs == other.DurationMs
            && TotalCostUsd == other.TotalCostUsd
            && InputTokens == other.InputTokens
            && OutputTokens == other.OutputTokens
            && Model == other.Model
            && Effort == other.Effort
            && FailureCategory == other.FailureCategory
            && HasStoredLog == other.HasStoredLog
            && CarriedOver == other.CarriedOver
            && CarriedFromRunId == other.CarriedFromRunId
            && Decisions.SequenceEqual(other.Decisions);

        public override int GetHashCode() => HashCode.Combine(WorkerRunId, State, Decisions.Count);
    }

    /// <summary>
    /// Consecutive transitions Foundry code made with no run between them, from <paramref name="StartedAt"/> until the
    /// next entry began; <paramref name="EndedAt"/> and <paramref name="DurationMs"/> are <see langword="null"/> while the
    /// issue is still in the last of them. <paramref name="Loops"/> are the steps in order, a stretch that repeated
    /// back to back given once with its repeat count. <paramref name="Bucket"/> is the Time Bucket every step counts
    /// toward (<c>claude_working</c>, <c>foundry_code</c>, <c>waiting</c> or <c>you</c>), and <see langword="null"/>
    /// when the steps' state is one no state type declares.
    /// </summary>
    public sealed record Steps(
        DateTimeOffset StartedAt,
        DateTimeOffset? EndedAt,
        long? DurationMs,
        string? Bucket,
        IReadOnlyList<TimelineStepLoop> Loops) : TimelineEntry
    {
        public bool Equals(Steps? other) =>
            other is not null
            && StartedAt == other.StartedAt
            && EndedAt == other.EndedAt
            && DurationMs == other.DurationMs
            && Bucket == other.Bucket
            && Loops.SequenceEqual(other.Loops);

        public override int GetHashCode() => HashCode.Combine(StartedAt, EndedAt, Loops.Count);
    }

    /// <summary>
    /// A person's action at <paramref name="At"/>. <paramref name="Action"/> is <c>question</c> (a question round, with
    /// <paramref name="Question"/>), <c>feedback</c> (pull request feedback Foundry consumed, with
    /// <paramref name="Feedback"/>), <c>decided</c> (details triage settled with no triage run to attach them to), or
    /// <c>transition</c> (a transition a person or operator caused, with <paramref name="Actor"/>,
    /// <paramref name="State"/> and <paramref name="Cause"/>).
    /// </summary>
    public sealed record Person(
        DateTimeOffset At,
        string Action,
        string? Actor,
        string? State,
        string? Cause,
        TimelineQuestionRound? Question,
        ClarificationFeedbackDetails? Feedback,
        IReadOnlyList<ClarificationDecisionDetails> Decisions) : TimelineEntry
    {
        public const string QuestionAction = "question";
        public const string FeedbackAction = "feedback";
        public const string DecidedAction = "decided";
        public const string TransitionAction = "transition";

        public bool Equals(Person? other) =>
            other is not null
            && At == other.At
            && Action == other.Action
            && Actor == other.Actor
            && State == other.State
            && Cause == other.Cause
            && Question == other.Question
            && Feedback == other.Feedback
            && Decisions.SequenceEqual(other.Decisions);

        public override int GetHashCode() => HashCode.Combine(At, Action, Decisions.Count);
    }
}

/// <summary>
/// Steps that ran <paramref name="Count"/> times back to back; a stretch that did not repeat has a count of 1.
/// </summary>
public sealed record TimelineStepLoop(IReadOnlyList<TimelineStep> Steps, int Count)
{
    public bool Equals(TimelineStepLoop? other) => other is not null && Count == other.Count && Steps.SequenceEqual(other.Steps);

    public override int GetHashCode() => HashCode.Combine(Steps.Count, Count);
}

/// <summary>One logged state the issue entered, by its wire token, and the cause it recorded.</summary>
public sealed record TimelineStep(string State, string? Cause);

/// <summary>
/// A question round: what was asked and when, and once answered, when and with what input. <paramref name="Input"/>
/// and <paramref name="AnsweredAt"/> are <see langword="null"/> while it is open.
/// </summary>
public sealed record TimelineQuestionRound(
    IReadOnlyList<InputQuestion> Questions,
    DateTimeOffset AskedAt,
    DateTimeOffset? AnsweredAt,
    IReadOnlyList<InputPartDetails>? Input)
{
    public bool Equals(TimelineQuestionRound? other) =>
        other is not null
        && Questions.SequenceEqual(other.Questions)
        && AskedAt == other.AskedAt
        && AnsweredAt == other.AnsweredAt
        && (Input ?? []).SequenceEqual(other.Input ?? []) && Input is null == other.Input is null;

    public override int GetHashCode() => HashCode.Combine(Questions.Count, AskedAt, AnsweredAt);
}
