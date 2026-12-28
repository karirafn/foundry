using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.Timeline;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;
using Foundry.Testing;

namespace Foundry.UnitTests.Modules.Issues.Features.Timeline.IssueTimelineComposerTests;

internal static class TimelineSamples
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    public static TimelineTransition Entered(
        string state,
        DateTimeOffset at,
        int round = 1,
        string? cause = null,
        WorkerRunId? runId = null,
        TransitionActor? actor = TransitionActor.System) =>
        new(state, round, at, cause, runId, actor);

    public static IssueRunSummary Run(
        WorkerRunId id,
        DateTimeOffset createdAt,
        string role = "implement",
        decimal? cost = null,
        string state = "completed",
        WorkerRunId? carriedFrom = null) =>
        new(
            id,
            role,
            Kind: null,
            state,
            createdAt,
            StartedAt: createdAt,
            EndedAt: state == "running" ? null : createdAt.AddMinutes(10),
            DurationMs: null,
            cost,
            InputTokens: null,
            OutputTokens: null,
            Model: null,
            Effort: null,
            FailureCategory: null,
            HasStoredLog: false,
            carriedFrom);

    public static TriageDecision Decision(string question) =>
        TriageDecision.Create(question, "Decided.", TriageDecisionGround.ImplementationDetail, ["src/a.cs:1 fact"]).ValueOrThrow();

    public static InputQuestion Question(string text) => new InputQuestion.Legacy(text, "Context.", recommendation: null);

    public static IssueTimeline Compose(
        IReadOnlyList<TimelineTransition> log,
        IReadOnlyList<IssueRunSummary>? runs = null,
        IReadOnlyList<Clarification>? clarifications = null,
        Guid? focusRunId = null,
        DowntimeHistory? downtime = null) =>
        IssueTimelineComposer.Compose(
            log,
            runs ?? [],
            clarifications ?? [],
            part => part switch
            {
                InputPart.Comments comments => new InputPartDetails.Comments(comments.Text),
                InputPart.ContinuedWithoutAnswer => new InputPartDetails.ContinuedWithoutAnswer(),
                _ => new InputPartDetails.DescriptionEdited(),
            },
            focusRunId,
            downtime);

    public static IReadOnlyList<TimelineEntry> EntriesOf(IssueTimeline timeline, int number) =>
        timeline.Rounds.Single(round => round.Number == number).Entries;
}
