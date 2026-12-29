using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Verdicts.ImplementVerdictTests;

public sealed class TryParseCriterionTests
{
    private static ImplementVerdict? Parse(string criterionTests) =>
        ImplementVerdict.TryParse(JsonNode.Parse(
            $$$"""{"friction":[],"outcome":"done","pullRequest":{"summary":"add page","changes":["Adds it."],"verification":["Ran it."],"criterionTests":{{{criterionTests}}}}}""")!.AsObject());

    private static IReadOnlyList<CriterionTestAnswer> Answers(ImplementVerdict? verdict) =>
        verdict.ShouldNotBeNull().PullRequest.ShouldNotBeNull().Description.ShouldNotBeNull().CriterionTests;

    [Fact]
    public void Entries_AreKeptInIdOrder()
    {
        // Act
        ImplementVerdict? verdict = Parse(
            """[{"id":"AC2","noTest":"A person checks it."},{"id":"AC1","tests":[{"file":"tests/A.cs","name":"Retries"}]}]""");

        // Assert
        Answers(verdict).ShouldBe(
        [
            new CriterionTestAnswer(CriterionId.For(1)!.Value, [new CriterionTest("tests/A.cs", "Retries")], null),
            new CriterionTestAnswer(CriterionId.For(2)!.Value, [], "A person checks it."),
        ]);
    }

    [Fact]
    public void NoEntries_ParseAsNone()
    {
        // Act
        ImplementVerdict? verdict = ImplementVerdict.TryParse(JsonNode.Parse(
            """{"friction":[],"outcome":"done","pullRequest":{"summary":"add page","changes":["Adds it."],"verification":["Ran it."]}}""")!.AsObject());

        // Assert
        Answers(verdict).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("""{"id":"AC1","noTest":"A"}""")]
    [InlineData("""[{"noTest":"A"}]""")]
    [InlineData("""[{"id":1,"noTest":"A"}]""")]
    [InlineData("""[{"id":"AC1","noTest":"A","extra":"B"}]""")]
    [InlineData("""[{"id":"AC1","noTest":["A"]}]""")]
    [InlineData("""[{"id":"AC1","tests":{"file":"a","name":"b"}}]""")]
    [InlineData("""[{"id":"AC1","tests":[{"file":"a"}]}]""")]
    [InlineData("""[{"id":"AC1","tests":[{"name":"b"}]}]""")]
    [InlineData("""[{"id":"AC1","tests":[{"file":"a","name":"b","line":3}]}]""")]
    [InlineData("""[{"id":"AC1","tests":["a"]}]""")]
    [InlineData("""["AC1"]""")]
    public void AShapeTheSchemaRejects_MakesTheVerdictInvalid(string criterionTests) =>
        Parse(criterionTests).ShouldBeNull();

    [Fact]
    public void AnEntryBreakingAValueRule_LosesOnlyTheDescription()
    {
        // Act
        ImplementVerdict? verdict = Parse($$"""[{"id":"AC1","noTest":"{{new string('a', PullRequestDescription.NoTestMaxLength + 1)}}"}]""");

        // Assert
        verdict.ShouldNotBeNull().PullRequest.ShouldNotBeNull().Description.ShouldBeNull();
    }
}
