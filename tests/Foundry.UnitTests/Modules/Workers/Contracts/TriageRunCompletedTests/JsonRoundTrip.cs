using System.Text.Json;

using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Contracts.TriageRunCompletedTests;

public sealed class JsonRoundTrip
{
    [Fact]
    public void WhenBlockedResultIsSerialized_EmitsTheBlockedDiscriminator()
    {
        // Arrange
        TriageResult result = new TriageResult.Blocked(
            TriageKind.Feature,
            [new TriageBlocker(15, "needs the retry policy")]);

        // Act
        string json = JsonSerializer.Serialize(result);

        // Assert
        JsonElement.Parse(json).GetProperty("$type").GetString().ShouldBe("blocked");
    }

    [Fact]
    public void WhenBlockedResultIsRoundTripped_KeepsKindAndBlockersInOrder()
    {
        // Arrange
        TriageResult original = new TriageResult.Blocked(
            TriageKind.Bug,
            [new TriageBlocker(31, "second by number, first named"), new TriageBlocker(15, "needs the retry policy")]);

        // Act
        TriageResult? deserialized = JsonSerializer.Deserialize<TriageResult>(JsonSerializer.Serialize(original));

        // Assert
        TriageResult.Blocked blocked = deserialized.ShouldBeOfType<TriageResult.Blocked>();
        blocked.ShouldSatisfyAllConditions(
            () => blocked.Kind.ShouldBe(TriageKind.Bug),
            () => blocked.BlockedBy.Select(blocker => blocker.IssueNumber).ShouldBe([31, 15]),
            () => blocked.BlockedBy.Select(blocker => blocker.Reason).ShouldBe(
                ["second by number, first named", "needs the retry policy"]));
    }

    [Fact]
    public void WhenAReadyResultWrittenBeforeDemandExistedIsRead_ItReadsDemandingWithNoReason()
    {
        // Arrange
        const string Stored = """{"$type":"ready","Kind":0,"Decisions":[]}""";

        // Act
        TriageResult? deserialized = JsonSerializer.Deserialize<TriageResult>(Stored);

        // Assert
        TriageResult.Ready ready = deserialized.ShouldBeOfType<TriageResult.Ready>();
        ready.ShouldSatisfyAllConditions(
            () => ready.Demand.ShouldBe(ImplementDemand.Demanding),
            () => ready.DemandReason.ShouldBeNull());
    }

    [Fact]
    public void WhenAReadyResultWithARoutineDemandIsRoundTripped_KeepsTheDemandAndItsReason()
    {
        // Arrange
        TriageResult original = new TriageResult.Ready(TriageKind.Documentation, [], ImplementDemand.Routine, "none");

        // Act
        TriageResult? deserialized = JsonSerializer.Deserialize<TriageResult>(JsonSerializer.Serialize(original));

        // Assert
        TriageResult.Ready ready = deserialized.ShouldBeOfType<TriageResult.Ready>();
        ready.ShouldSatisfyAllConditions(
            () => ready.Demand.ShouldBe(ImplementDemand.Routine),
            () => ready.DemandReason.ShouldBe("none"));
    }

    [Fact]
    public void WhenAReadyResultWrittenBeforeScreenshotsExistedIsRead_ItReadsNoneWithNoReason()
    {
        // Arrange
        const string Stored = """{"$type":"ready","Kind":0,"Decisions":[],"Demand":"routine","DemandReason":"none"}""";

        // Act
        TriageResult? deserialized = JsonSerializer.Deserialize<TriageResult>(Stored);

        // Assert
        TriageResult.Ready ready = deserialized.ShouldBeOfType<TriageResult.Ready>();
        ready.ShouldSatisfyAllConditions(
            () => ready.Screenshots.ShouldBe(ScreenshotRequirement.None),
            () => ready.ScreenshotsReason.ShouldBeNull());
    }

    [Fact]
    public void WhenAReadyResultRequiringScreenshotsIsRoundTripped_KeepsTheRequirementAndItsReason()
    {
        // Arrange
        TriageResult original = new TriageResult.Ready(
            TriageKind.Feature,
            [],
            ImplementDemand.Routine,
            "none",
            ScreenshotRequirement.Required,
            "Adds a settings dialog.");

        // Act
        TriageResult? deserialized = JsonSerializer.Deserialize<TriageResult>(JsonSerializer.Serialize(original));

        // Assert
        TriageResult.Ready ready = deserialized.ShouldBeOfType<TriageResult.Ready>();
        ready.ShouldSatisfyAllConditions(
            () => ready.Screenshots.ShouldBe(ScreenshotRequirement.Required),
            () => ready.ScreenshotsReason.ShouldBe("Adds a settings dialog."));
    }

    [Fact]
    public void WhenAReadyResultRequiringScreenshotsIsSerialized_WritesTheRequiredToken()
    {
        // Arrange
        TriageResult original = new TriageResult.Ready(
            TriageKind.Feature, [], ImplementDemand.Routine, "none", ScreenshotRequirement.Required, "Adds a dialog.");

        // Act
        string json = JsonSerializer.Serialize(original);

        // Assert
        JsonElement.Parse(json).GetProperty("Screenshots").GetString().ShouldBe("required");
    }

    [Fact]
    public void TwoReadyResultsDifferingOnlyInScreenshots_AreNotEqual()
    {
        // Arrange
        TriageResult.Ready none = new(TriageKind.Feature, [], ImplementDemand.Routine, "none", ScreenshotRequirement.None, "x");
        TriageResult.Ready required = new(TriageKind.Feature, [], ImplementDemand.Routine, "none", ScreenshotRequirement.Required, "x");

        // Act
        bool equal = none.Equals(required);

        // Assert
        equal.ShouldBeFalse();
    }

    [Fact]
    public void WhenAReadyResultWrittenBeforeDescriptionItemsExistedIsRead_ItReadsNoItems()
    {
        // Arrange
        const string Stored =
            """{"$type":"ready","Kind":0,"Decisions":[],"Demand":"routine","DemandReason":"none","Screenshots":"none","ScreenshotsReason":"none"}""";

        // Act
        TriageResult? deserialized = JsonSerializer.Deserialize<TriageResult>(Stored);

        // Assert
        deserialized.ShouldBeOfType<TriageResult.Ready>().DescriptionItems.ShouldBeEmpty();
    }

    [Fact]
    public void WhenAReadyResultWithDescriptionItemsIsRoundTripped_KeepsTheItemsInOrder()
    {
        // Arrange
        TriageResult original = new TriageResult.Ready(
            TriageKind.Feature,
            [],
            ImplementDemand.Routine,
            "none",
            ScreenshotRequirement.None,
            "none",
            ["The post-merge steps under Notes.", "The commands run and their outcome (AC 8)."]);

        // Act
        TriageResult? deserialized = JsonSerializer.Deserialize<TriageResult>(JsonSerializer.Serialize(original));

        // Assert
        deserialized.ShouldBeOfType<TriageResult.Ready>().DescriptionItems
            .ShouldBe(["The post-merge steps under Notes.", "The commands run and their outcome (AC 8)."]);
    }

    [Fact]
    public void WhenTwoReadyResultsDifferOnlyInDescriptionItemOrder_TheyAreNotEqual()
    {
        // Arrange
        TriageResult.Ready first = new(TriageKind.Feature, [], DescriptionItems: ["One.", "Two."]);

        // Act
        bool equal = first == new TriageResult.Ready(TriageKind.Feature, [], DescriptionItems: ["Two.", "One."]);

        // Assert
        equal.ShouldBeFalse();
    }
}
