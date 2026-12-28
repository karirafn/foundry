using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.Timeline;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Issues.Features.Timeline.IssueTimelineComposerTests.TimelineSamples;

namespace Foundry.UnitTests.Modules.Issues.Features.Timeline.IssueTimelineComposerTests;
public sealed class PersonEntries
{
    [Fact]
    public void AnAnsweredQuestionRound_IsAPersonEntryWithItsQuestionsAndInput()
    {
        // Arrange
        WorkerRunId triage = WorkerRunId.New();
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("triage_in_progress", T0.AddMinutes(1), runId: triage),
            Entered("awaiting_input", T0.AddMinutes(5), runId: triage),
            Entered("triage_queued", T0.AddMinutes(60), actor: TransitionActor.Person),
        ];
        Clarification.Asked asked = Clarification.Ask([Question("Which colour?")], T0.AddMinutes(5), triage)
            .Answer(new ClarificationInput([new InputPart.Comments("Blue.")]), T0.AddMinutes(60));

        // Act
        IssueTimeline timeline = Compose(log, [Run(triage, T0.AddMinutes(1), role: "triage")], [asked]);

        // Assert
        TimelineEntry.Person person = timeline.Rounds[0].Entries.OfType<TimelineEntry.Person>().ShouldHaveSingleItem();
        person.ShouldSatisfyAllConditions(
            () => (person.Action, person.At).ShouldBe((TimelineEntry.Person.QuestionAction, T0.AddMinutes(5))),
            () => person.Question.ShouldBe(new TimelineQuestionRound(
                [Question("Which colour?")],
                T0.AddMinutes(5),
                T0.AddMinutes(60),
                [new InputPartDetails.Comments("Blue.")])));
    }

    [Fact]
    public void AnUnansweredQuestionRound_IsTheLastEntryOfItsRound()
    {
        // Arrange
        WorkerRunId triage = WorkerRunId.New();
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("triage_in_progress", T0.AddMinutes(1), runId: triage),
            Entered("awaiting_input", T0.AddMinutes(6), runId: triage),
        ];
        Clarification.Asked asked = Clarification.Ask([Question("Which colour?")], T0.AddMinutes(5), triage);

        // Act
        IssueTimeline timeline = Compose(log, [Run(triage, T0.AddMinutes(1), role: "triage")], [asked]);

        // Assert
        TimelineEntry.Person last = timeline.Rounds[0].Entries[^1].ShouldBeOfType<TimelineEntry.Person>();
        (last.Action, last.Question!.AnsweredAt).ShouldBe((TimelineEntry.Person.QuestionAction, (DateTimeOffset?)null));
    }

    [Fact]
    public void ContinuingWithoutAnAnswer_IsTheQuestionRoundsInputRatherThanASecondEntry()
    {
        // Arrange
        WorkerRunId triage = WorkerRunId.New();
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("awaiting_input", T0.AddMinutes(5), runId: triage),
            Entered("queued", T0.AddMinutes(30), actor: TransitionActor.Operator),
        ];
        Clarification.Asked asked = Clarification.Ask([Question("Which colour?")], T0.AddMinutes(5), triage)
            .Answer(new ClarificationInput([new InputPart.ContinuedWithoutAnswer()]), T0.AddMinutes(30));

        // Act
        IssueTimeline timeline = Compose(log, [Run(triage, T0.AddMinutes(1), role: "triage")], [asked]);

        // Assert
        timeline.Rounds[0].Entries.OfType<TimelineEntry.Person>().ShouldHaveSingleItem().Question!.Input
            .ShouldBe([new InputPartDetails.ContinuedWithoutAnswer()]);
    }

    [Fact]
    public void ReviewFeedback_OpensTheRoundItStartsWithItsComments()
    {
        // Arrange
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("review", T0.AddMinutes(5)),
            Entered("revision_queued", T0.AddMinutes(30), round: 2, cause: "review_feedback", actor: TransitionActor.Person),
        ];
        Clarification.Requested requested = Clarification.Request([new ReviewComment("Rename it.", "src/a.cs", 3)], 0, T0.AddMinutes(20));

        // Act
        IssueTimeline timeline = Compose(log, clarifications: [requested]);

        // Assert
        TimelineEntry.Person first = EntriesOf(timeline, 2)[0].ShouldBeOfType<TimelineEntry.Person>();
        first.ShouldSatisfyAllConditions(
            () => (first.Action, first.At).ShouldBe((TimelineEntry.Person.FeedbackAction, T0.AddMinutes(20))),
            () => first.Feedback.ShouldBe(new ClarificationFeedbackDetails([new ReviewCommentDetails("Rename it.", "src/a.cs", 3)], 0)));
        EntriesOf(timeline, 2).OfType<TimelineEntry.Person>().ShouldHaveSingleItem();
    }

    [Fact]
    public void ATransitionAPersonCaused_IsAPersonEntryAtItsTime()
    {
        // Arrange
        TimelineTransition[] log =
        [
            Entered("detected", T0),
            Entered("review", T0.AddMinutes(5)),
            Entered("completed", T0.AddMinutes(90), cause: "merged", actor: TransitionActor.Person),
        ];

        // Act
        IssueTimeline timeline = Compose(log);

        // Assert
        timeline.Rounds[0].Entries[^1].ShouldBe(new TimelineEntry.Person(
            T0.AddMinutes(90), TimelineEntry.Person.TransitionAction, "person", "completed", "merged", null, null, []));
    }

    [Fact]
    public void DecisionsTriageSettledItself_AttachToThatTriageRun()
    {
        // Arrange
        WorkerRunId triage = WorkerRunId.New();
        TimelineTransition[] log = [Entered("detected", T0), Entered("triage_in_progress", T0.AddMinutes(1), runId: triage)];
        Clarification.Decided decided = Clarification.Decide([Decision("Which table?")], T0.AddMinutes(4));

        // Act
        IssueTimeline timeline = Compose(log, [Run(triage, T0.AddMinutes(1), role: "triage")], [decided]);

        // Assert
        timeline.Rounds[0].Entries.OfType<TimelineEntry.Run>().ShouldHaveSingleItem().Decisions
            .Select(decision => decision.Question).ShouldBe(["Which table?"]);
        timeline.Rounds[0].Entries.OfType<TimelineEntry.Person>().ShouldBeEmpty();
    }

    [Fact]
    public void AQuestionRoundsDecisions_AttachToTheRunThatAsked()
    {
        // Arrange
        WorkerRunId older = WorkerRunId.New();
        WorkerRunId asking = WorkerRunId.New();
        Clarification.Asked asked = Clarification.Ask([Question("Which colour?")], [Decision("Which table?")], T0.AddMinutes(5), asking);

        // Act
        IssueTimeline timeline = Compose(
            [Entered("detected", T0)],
            [Run(older, T0.AddMinutes(1), role: "triage"), Run(asking, T0.AddMinutes(2), role: "implement")],
            [asked]);

        // Assert
        timeline.Rounds[0].Entries.OfType<TimelineEntry.Run>().Select(run => run.Decisions.Count).ShouldBe([0, 1]);
    }

    [Fact]
    public void DecisionsWithNoTriageRunBeforeThem_StayOnTheirPersonEntry()
    {
        // Arrange
        Clarification.Decided decided = Clarification.Decide([Decision("Which table?")], T0.AddMinutes(4));

        // Act
        IssueTimeline timeline = Compose([Entered("detected", T0)], [Run(WorkerRunId.New(), T0.AddMinutes(5), role: "triage")], [decided]);

        // Assert
        TimelineEntry.Person person = timeline.Rounds[0].Entries.OfType<TimelineEntry.Person>().ShouldHaveSingleItem();
        (person.Action, person.Decisions.Count).ShouldBe((TimelineEntry.Person.DecidedAction, 1));
    }
}
