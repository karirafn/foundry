using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.SuggestionDraftTests;

public sealed class Parse
{
    [Fact]
    public void WhenEveryFieldIsValid_BuildsTheDraft()
    {
        // Arrange
        SuggestionProposal proposal = IntakeBuilder.Proposal(benefit: 5, entryIds: ["e1", "e2"]);

        // Act
        Result<SuggestionDraft> result = SuggestionDraft.Parse(proposal);

        // Assert
        SuggestionDraft draft = result.ShouldBeOfType<Result<SuggestionDraft>.Success>().Value;
        draft.ShouldSatisfyAllConditions(
            () => draft.Target.IsFoundry.ShouldBeTrue(),
            () => draft.Type.ShouldBe(SuggestionType.Feature),
            () => draft.Benefit.Value.ShouldBe(5),
            () => draft.Effort.ShouldBe(Effort.S),
            () => draft.Confidence.ShouldBe(Confidence.Medium),
            () => draft.AcceptanceCriteria.ShouldHaveSingleItem().Value.ShouldBe("The template has a test command field."),
            () => draft.EntryIds.Select(id => id.Value).ShouldBe(["e1", "e2"]));
    }

    private static readonly Dictionary<string, SuggestionProposal> InvalidProposals = new()
    {
        ["blank title"] = IntakeBuilder.Proposal() with { Title = " " },
        ["missing summary"] = IntakeBuilder.Proposal() with { Summary = null },
        ["empty change"] = IntakeBuilder.Proposal() with { Change = "" },
        ["no acceptance criterion"] = IntakeBuilder.Proposal() with { AcceptanceCriteria = [] },
        ["blank acceptance criterion"] = IntakeBuilder.Proposal() with { AcceptanceCriteria = ["ok", " "] },
        ["unknown type"] = IntakeBuilder.Proposal() with { Type = "chore" },
        ["benefit 0"] = IntakeBuilder.Proposal(benefit: 0),
        ["benefit 6"] = IntakeBuilder.Proposal(benefit: 6),
        ["unknown effort"] = IntakeBuilder.Proposal() with { Effort = "XL" },
        ["unknown confidence"] = IntakeBuilder.Proposal() with { Confidence = "certain" },
        ["no entry id"] = IntakeBuilder.Proposal(entryIds: []),
    };

    [Theory]
    [InlineData("blank title", "title")]
    [InlineData("missing summary", "summary")]
    [InlineData("empty change", "change")]
    [InlineData("no acceptance criterion", "acceptance_criteria")]
    [InlineData("blank acceptance criterion", "acceptance_criteria")]
    [InlineData("unknown type", "type")]
    [InlineData("benefit 0", "benefit")]
    [InlineData("benefit 6", "benefit")]
    [InlineData("unknown effort", "effort")]
    [InlineData("unknown confidence", "confidence")]
    [InlineData("no entry id", "entry_ids")]
    public void WhenAFieldFailsItsValueObject_FailsAsSchemaInvalidNamingTheField(string invalidCase, string field)
    {
        // Arrange
        SuggestionProposal proposal = InvalidProposals[invalidCase];

        // Act
        Result<SuggestionDraft> result = SuggestionDraft.Parse(proposal);

        // Assert
        Error error = result.ShouldBeOfType<Result<SuggestionDraft>.Failure>().Error;
        error.ShouldSatisfyAllConditions(
            () => error.Code.ShouldBe("schema_invalid"),
            () => error.Message.ShouldBe(field));
    }
}
