using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.SuggestionIntakeTests;

public sealed class Reverts
{
    private static readonly DateTimeOffset MergedAt = RaisedAt.AddDays(2);
    private static readonly DateTimeOffset RevertedAt = RaisedAt.AddDays(5);
    private static readonly MetricEntry E1 = Entry("e1");

    private static Suggestion Merged()
    {
        Suggestion suggestion = RaiseOpen(E1);
        suggestion.MarkIssueCreated(7, "https://github.com/owner/repo/issues/7", triggerLabelApplied: true, RaisedAt.AddDays(1)).ShouldBeTrue();
        suggestion.MarkMerged(MergedAt, pullRequestUrl: null).ShouldBeTrue();
        return suggestion;
    }

    private static SuggestionProposal RevertOf(Suggestion suggestion, int benefit = 4) =>
        Proposal(benefit) with { RevertOf = suggestion.Id };

    private static IntakeResult TakeInReverts(ImprovementVerdict verdict, params Suggestion[] stored) =>
        TakeIn(ImprovementRole.Retrospective, verdict, [E1], stored: stored, at: RevertedAt);

    [Fact]
    public void WhenARevertNamesAMergedSuggestion_RaisesANewSuggestionInVettingThatRevertsIt()
    {
        // Arrange
        Suggestion merged = Merged();

        // Act
        IntakeResult result = TakeInReverts(Proposing(RevertOf(merged)), merged);

        // Assert
        Suggestion revert = result.Raised.ShouldHaveSingleItem();
        revert.ShouldSatisfyAllConditions(
            () => result.Drops.ShouldBeEmpty(),
            () => revert.Id.ShouldNotBe(merged.Id),
            () => revert.RevertOf.ShouldBe(merged.Id),
            () => revert.State.ShouldBe(SuggestionState.Vetting),
            () => merged.State.ShouldBe(SuggestionState.Merged));
    }

    [Fact]
    public void WhenARevertNamesAMeasuredSuggestion_RaisesIt()
    {
        // Arrange
        Suggestion measured = Merged();
        measured.MarkMeasured(Measurement.WithoutWindow, MergedAt.AddDays(1)).ShouldBeTrue();

        // Act
        IntakeResult result = TakeInReverts(Proposing(RevertOf(measured)), measured);

        // Assert
        result.Raised.ShouldHaveSingleItem().RevertOf.ShouldBe(measured.Id);
    }

    [Fact]
    public void WhenARevertNamesAnOpenSuggestion_DropsItAsUnknownSuggestionId()
    {
        // Arrange
        Suggestion open = RaiseOpen(E1);

        // Act
        IntakeResult result = TakeInReverts(Proposing(RevertOf(open)), open);

        // Assert
        result.Raised.ShouldBeEmpty();
        result.Drops.ShouldHaveSingleItem().ShouldBe(
            new IntakeDrop(IntakeDropReason.UnknownSuggestionId, "proposal 1", open.Id.Value.ToString()));
    }

    [Fact]
    public void WhenARevertNamesASuggestionTheRoleWasNotGiven_DropsItAsUnknownSuggestionId()
    {
        // Arrange
        SuggestionId unknown = SuggestionId.New();

        // Act
        IntakeResult result = TakeInReverts(Proposing(Proposal() with { RevertOf = unknown }));

        // Assert
        result.Raised.ShouldBeEmpty();
        result.Drops.ShouldHaveSingleItem().ShouldBe(
            new IntakeDrop(IntakeDropReason.UnknownSuggestionId, "proposal 1", unknown.Value.ToString()));
    }

    [Fact]
    public void WhenARevertCitesAnEntryNotSupplied_DropsItAsUnknownEntry()
    {
        // Arrange
        Suggestion merged = Merged();

        // Act
        IntakeResult result = TakeInReverts(Proposing(Proposal(entryIds: ["e9"]) with { RevertOf = merged.Id }), merged);

        // Assert
        result.Raised.ShouldBeEmpty();
        result.Drops.ShouldHaveSingleItem().Reason.ShouldBe(IntakeDropReason.UnknownEntry);
    }

    [Fact]
    public void WhenARevertsBenefitIsBelowTheMinimum_DropsIt()
    {
        // Arrange
        Suggestion merged = Merged();

        // Act
        IntakeResult result = TakeInReverts(Proposing(RevertOf(merged, benefit: 2)), merged);

        // Assert
        result.Raised.ShouldBeEmpty();
        result.Drops.ShouldHaveSingleItem().Reason.ShouldBe(IntakeDropReason.BenefitBelowMinimum);
    }

    [Fact]
    public void WhenRevertsAndNewSuggestionsTogetherExceedTheLimit_TheLowestBenefitIsDroppedOverLimit()
    {
        // Arrange
        Suggestion merged = Merged();
        SuggestionProposal[] proposals =
        [
            Proposal(5, title: "One"),
            Proposal(5, title: "Two"),
            Proposal(5, title: "Three"),
            Proposal(5, title: "Four"),
            RevertOf(merged, benefit: 5),
            RevertOf(merged, benefit: 3),
        ];

        // Act
        IntakeResult result = TakeInReverts(Proposing(proposals), merged);

        // Assert
        result.Raised.Count.ShouldBe(ImprovementThresholds.MaxNewPerRetrospective);
        result.Raised.Count(s => s.RevertOf is not null).ShouldBe(1);
        result.Drops.ShouldHaveSingleItem().ShouldBe(
            new IntakeDrop(IntakeDropReason.OverLimit, "proposal 6", $"limit {ImprovementThresholds.MaxNewPerRetrospective}"));
    }

    [Fact]
    public void WhenAProposalNamesFiles_TheRaisedSuggestionKeepsThem()
    {
        // Act
        IntakeResult result = TakeIn(
            ImprovementRole.Retrospective,
            Proposing(Proposal() with { Files = ["src/A.cs", "docs/b.md"] }),
            [E1]);

        // Assert
        Suggestion raised = result.Raised.ShouldHaveSingleItem();
        raised.ShouldSatisfyAllConditions(
            () => raised.Files.ShouldBe(["src/A.cs", "docs/b.md"]),
            () => raised.RevertOf.ShouldBeNull());
    }

    [Fact]
    public void WhenAProposalNamesNoFiles_TheRaisedSuggestionHasNone()
    {
        // Act
        IntakeResult result = TakeIn(ImprovementRole.Retrospective, Proposing(Proposal()), [E1]);

        // Assert
        result.Raised.ShouldHaveSingleItem().Files.ShouldBeEmpty();
    }

    [Fact]
    public void WhenAProposalNamesABlankFile_DropsItAsSchemaInvalid()
    {
        // Act
        IntakeResult result = TakeIn(
            ImprovementRole.Retrospective,
            Proposing(Proposal() with { Files = ["src/A.cs", " "] }),
            [E1]);

        // Assert
        result.Raised.ShouldBeEmpty();
        result.Drops.ShouldHaveSingleItem().ShouldBe(new IntakeDrop(IntakeDropReason.SchemaInvalid, "proposal 1", "files"));
    }
}
