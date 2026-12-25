using System.Text.Json;

using Foundry.Modules.Workers.Contracts;
using Foundry.Shared.Infrastructure.Outbox;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Contracts.RunPublishFactsTests;

public sealed class JsonRead
{
    [Fact]
    public void FactsStoredBeforeRevertedPathsExisted_ReadAsNoRevertedPaths()
    {
        // Arrange
        const string Json = """{"PushedHeadSha":"abc","PullRequestUrl":null,"DivergedSideBranch":null,"BranchCommitCount":1,"DivergenceReason":null}""";

        // Act
        RunPublishFacts? facts = JsonSerializer.Deserialize<RunPublishFacts>(Json, OutboxSerializerOptions.Default);

        // Assert
        facts.ShouldNotBeNull().RevertedPaths.ShouldBeEmpty();
    }

    [Fact]
    public void FactsWithRevertedPaths_RoundTripThroughTheOutboxOptions()
    {
        // Arrange
        RunPublishFacts original = new("abc", null, null, 1, RevertedPaths: ["assets/logo.png"]);

        // Act
        RunPublishFacts? read = JsonSerializer.Deserialize<RunPublishFacts>(
            JsonSerializer.Serialize(original, OutboxSerializerOptions.Default),
            OutboxSerializerOptions.Default);

        // Assert
        read.ShouldNotBeNull().RevertedPaths.ShouldBe(["assets/logo.png"]);
    }

    [Fact]
    public void FactsBuiltWithoutRevertedPaths_HaveNone()
    {
        // Act
        RunPublishFacts facts = new("abc", null, null, 1);

        // Assert
        facts.RevertedPaths.ShouldBeEmpty();
    }
}
