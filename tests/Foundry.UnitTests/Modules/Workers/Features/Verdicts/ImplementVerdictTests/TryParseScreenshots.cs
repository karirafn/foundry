using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Verdicts.ImplementVerdictTests;

public sealed class TryParseScreenshots
{
    private static ImplementVerdict? Parse(string screenshots) =>
        ImplementVerdict.TryParse(JsonNode.Parse(
            $$$"""{"friction":[],"outcome":"done","pullRequest":{"summary":"add page","changes":["Adds it."],"verification":["Ran it."],"screenshots":{{{screenshots}}}}}""")!.AsObject());

    private static (string File, string Caption)[] Listed(ImplementVerdict? verdict) =>
        [.. verdict.ShouldNotBeNull().PullRequest.ShouldNotBeNull().Screenshots.Select(entry => (entry.File.Value, entry.Caption.Value))];

    [Fact]
    public void ListedScreenshots_AreKeptInOrder()
    {
        // Act
        ImplementVerdict? verdict = Parse("""[{"file":"before.png","caption":"Before"},{"file":"after.png","caption":"After"}]""");

        // Assert
        Listed(verdict).ShouldBe([("before.png", "Before"), ("after.png", "After")]);
    }

    [Fact]
    public void NoScreenshots_ParseAsAnEmptyList()
    {
        // Act
        ImplementVerdict? verdict = ImplementVerdict.TryParse(JsonNode.Parse(
            """{"friction":[],"outcome":"done","pullRequest":{"summary":"add page","changes":["Adds it."],"verification":["Ran it."]}}""")!.AsObject());

        // Assert
        Listed(verdict).ShouldBeEmpty();
    }

    [Fact]
    public void AnEntryBreakingTheNameOrCaptionRules_IsDroppedAndTheVerdictKept()
    {
        // Act
        ImplementVerdict? verdict = Parse(
            """[{"file":"../etc.png","caption":"Escapes"},{"file":"ok.png","caption":"Kept"},{"file":"two.png","caption":"a\nb"},{"file":"ok.png","caption":"Repeated"}]""");

        // Assert
        Listed(verdict).ShouldBe([("ok.png", "Kept")]);
    }

    [Theory]
    [InlineData("""{"file":"a.png","caption":"A"}""")]
    [InlineData("""[{"file":"a.png"}]""")]
    [InlineData("""[{"file":"a.png","caption":"A","alt":"extra"}]""")]
    [InlineData("""[{"file":1,"caption":"A"}]""")]
    [InlineData("""["a.png"]""")]
    public void AShapeTheSchemaRejects_MakesTheVerdictInvalid(string screenshots) =>
        Parse(screenshots).ShouldBeNull();

    [Fact]
    public void MoreThanTwentyScreenshots_MakeTheVerdictInvalid()
    {
        // Arrange
        string entries = string.Join(',', Enumerable.Range(0, ListedScreenshot.MaxCount + 1).Select(index => $$"""{"file":"s{{index}}.png","caption":"C"}"""));

        // Act
        ImplementVerdict? verdict = Parse($"[{entries}]");

        // Assert
        verdict.ShouldBeNull();
    }

    private static ImplementVerdict? ParseWithPullRequestMember(string member) =>
        ImplementVerdict.TryParse(JsonNode.Parse(
            $$$"""{"friction":[],"outcome":"done","pullRequest":{"summary":"add page","changes":["Adds it."],"verification":["Ran it."],{{{member}}}}}""")!.AsObject());

    [Fact]
    public void AScreenshotsSkippedReason_IsKeptInTheDescription()
    {
        // Act
        ImplementVerdict? verdict = ParseWithPullRequestMember(""" "screenshotsSkipped":"This run changed no rendered UI." """);

        // Assert
        verdict.ShouldNotBeNull().PullRequest.ShouldNotBeNull().Description.ShouldNotBeNull()
            .ScreenshotsSkipped.ShouldBe("This run changed no rendered UI.");
    }

    [Fact]
    public void NoScreenshotsSkippedReason_ReadsAsNone()
    {
        // Act
        ImplementVerdict? verdict = Parse("[]");

        // Assert
        verdict.ShouldNotBeNull().PullRequest.ShouldNotBeNull().Description.ShouldNotBeNull().ScreenshotsSkipped.ShouldBeNull();
    }

    [Fact]
    public void AScreenshotsSkippedReasonThatIsNotAString_MakesTheVerdictInvalid() =>
        ParseWithPullRequestMember(""" "screenshotsSkipped":["no UI"] """).ShouldBeNull();
}
