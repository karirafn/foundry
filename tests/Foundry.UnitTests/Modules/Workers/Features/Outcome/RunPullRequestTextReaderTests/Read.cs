using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Outcome;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.RunPullRequestTextReaderTests;

public sealed class Read
{
    private static JsonObject Json(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void WhenTheVerdictCarriesEveryField_KeepsThemAsWritten()
    {
        // Act
        RunPullRequestText? text = RunPullRequestTextReader.Read(Json(
            """{"friction":[],"outcome":"done","pullRequest":{"summary":"add retry","cause":"It timed out.","changes":["Adds retry."],"verification":["Ran it."],"attention":["Check staging."],"notes":"None."}}"""));

        // Assert
        text.ShouldBe(new RunPullRequestText(
            "add retry",
            new RunPullRequestDescription("It timed out.", ["Adds retry."], ["Ran it."], ["Check staging."], "None.")));
    }

    [Fact]
    public void WhenAFieldHasTheWrongType_ItReadsAsAbsent()
    {
        // Act
        RunPullRequestText? text = RunPullRequestTextReader.Read(Json(
            """{"pullRequest":{"summary":1,"changes":"Adds retry.","verification":["Ran it."],"notes":2}}"""));

        // Assert
        text.ShouldBe(new RunPullRequestText(null, new RunPullRequestDescription(null, [], ["Ran it."], [], null)));
    }

    [Fact]
    public void WhenTheVerdictListsScreenshots_KeepsTheValidOnesInOrder()
    {
        // Act
        RunPullRequestText? text = RunPullRequestTextReader.Read(Json(
            """{"pullRequest":{"summary":"add page","changes":["Adds it."],"verification":["Ran it."],"screenshots":[{"file":"before.png","caption":"Before"},{"file":"Bad.png","caption":"Dropped"},{"file":"after.png","caption":"After"},{"file":"before.png","caption":"Repeated"}]}}"""));

        // Assert
        text.ShouldNotBeNull().Screenshots.Select(entry => (entry.File.Value, entry.Caption.Value))
            .ShouldBe([("before.png", "Before"), ("after.png", "After")]);
    }

    [Fact]
    public void WhenTheScreenshotsHaveTheWrongShape_TheyReadAsNone()
    {
        // Act
        RunPullRequestText? text = RunPullRequestTextReader.Read(Json(
            """{"pullRequest":{"summary":"add page","screenshots":"before.png"}}"""));

        // Assert
        text.ShouldNotBeNull().Screenshots.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("""{"friction":[],"outcome":"done"}""")]
    [InlineData("""{"pullRequest":{}}""")]
    [InlineData("""{"pullRequest":{"body":"Adds retry."}}""")]
    public void WhenThereIsNoPullRequestText_ReturnsNull(string json)
    {
        // Act
        RunPullRequestText? text = RunPullRequestTextReader.Read(Json(json));

        // Assert
        text.ShouldBeNull();
    }

    [Fact]
    public void WhenTheVerdictSaysWhyNoScreenshotsWereTaken_KeepsTheReasonAsWritten()
    {
        // Act
        RunPullRequestText? text = RunPullRequestTextReader.Read(Json(
            """{"pullRequest":{"summary":"add page","changes":["Adds it."],"verification":["Ran it."],"screenshotsSkipped":" Chromium failed to start "}}"""));

        // Assert
        text.ShouldNotBeNull().Description.ShouldNotBeNull().ScreenshotsSkipped.ShouldBe(" Chromium failed to start ");
    }

    [Fact]
    public void WhenTheVerdictCarriesOnlyAScreenshotsSkippedReason_TheDescriptionKeepsIt()
    {
        // Act
        RunPullRequestText? text = RunPullRequestTextReader.Read(Json(
            """{"pullRequest":{"screenshotsSkipped":"No rendered UI changed."}}"""));

        // Assert
        text.ShouldBe(new RunPullRequestText(null, new RunPullRequestDescription(null, [], [], [], null, "No rendered UI changed.")));
    }

    [Fact]
    public void WhenTheVerdictAnswersDescriptionItems_KeepsTheAnswersAsWritten()
    {
        // Act
        RunPullRequestText? text = RunPullRequestTextReader.Read(Json(
            """{"pullRequest":{"summary":"add page","changes":["Adds it."],"verification":["Ran it."],"descriptionItems":[{"id":"D2","text":"Two."},{"id":"D9","text":"Kept raw."}]}}"""));

        // Assert
        text.ShouldNotBeNull().Description.ShouldNotBeNull().DescriptionItems
            .ShouldBe([new RunDescriptionItemAnswer("D2", "Two."), new RunDescriptionItemAnswer("D9", "Kept raw.")]);
    }

    [Fact]
    public void WhenTheDescriptionItemsHaveTheWrongShape_TheyReadAsNone()
    {
        // Act
        RunPullRequestText? text = RunPullRequestTextReader.Read(Json(
            """{"pullRequest":{"summary":"add page","changes":["Adds it."],"verification":["Ran it."],"descriptionItems":[{"id":"D1"}]}}"""));

        // Assert
        text.ShouldNotBeNull().Description.ShouldNotBeNull().DescriptionItems.ShouldBeEmpty();
    }
}
