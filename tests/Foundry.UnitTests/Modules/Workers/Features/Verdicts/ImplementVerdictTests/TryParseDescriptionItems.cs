using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Verdicts.ImplementVerdictTests;

public sealed class TryParseDescriptionItems
{
    private static ImplementVerdict? Parse(string descriptionItems) =>
        ImplementVerdict.TryParse(JsonNode.Parse(
            $$$"""{"friction":[],"outcome":"done","pullRequest":{"summary":"add page","changes":["Adds it."],"verification":["Ran it."],"descriptionItems":{{{descriptionItems}}}}}""")!.AsObject());

    private static (string Id, string Text)[] Answers(ImplementVerdict? verdict) =>
        [.. verdict.ShouldNotBeNull().PullRequest.ShouldNotBeNull().Description.ShouldNotBeNull()
            .DescriptionItems.Select(answer => (answer.Id.ToString(), answer.Text))];

    [Fact]
    public void Answers_AreKeptInIdOrder()
    {
        // Act
        ImplementVerdict? verdict = Parse("""[{"id":"D2","text":"Ran `make smoke`: passed."},{"id":"D1","text":"- [ ] Check the logo."}]""");

        // Assert
        Answers(verdict).ShouldBe([("D1", "- [ ] Check the logo."), ("D2", "Ran `make smoke`: passed.")]);
    }

    [Fact]
    public void NoAnswers_ParseAsNone()
    {
        // Act
        ImplementVerdict? verdict = ImplementVerdict.TryParse(JsonNode.Parse(
            """{"friction":[],"outcome":"done","pullRequest":{"summary":"add page","changes":["Adds it."],"verification":["Ran it."]}}""")!.AsObject());

        // Assert
        Answers(verdict).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("""{"id":"D1","text":"A"}""")]
    [InlineData("""[{"id":"D1"}]""")]
    [InlineData("""[{"text":"A"}]""")]
    [InlineData("""[{"id":"D1","text":"A","extra":"B"}]""")]
    [InlineData("""[{"id":1,"text":"A"}]""")]
    [InlineData("""[{"id":"D1","text":["A"]}]""")]
    [InlineData("""["D1"]""")]
    public void AShapeTheSchemaRejects_MakesTheVerdictInvalid(string descriptionItems) =>
        Parse(descriptionItems).ShouldBeNull();

    [Fact]
    public void AnAnswerBreakingAValueRule_LosesOnlyTheDescription()
    {
        // Act
        ImplementVerdict? verdict = Parse($$"""[{"id":"D1","text":"{{new string('a', PullRequestDescription.DescriptionItemMaxLength + 1)}}"}]""");

        // Assert
        verdict.ShouldNotBeNull().PullRequest.ShouldNotBeNull().Description.ShouldBeNull();
    }
}
