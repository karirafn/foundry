using System.Text.Json;

using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.FailureReasonTests;

public sealed class AgentKilled
{
    [Fact]
    public void CategoryToken_IsAgentKilled()
    {
        // Arrange
        FailureReason reason = new FailureReason.AgentKilled(15);

        // Act
        string token = reason.CategoryToken;

        // Assert
        token.ShouldBe("agent_killed");
    }

    [Fact]
    public void Summary_NamesTheSignal()
    {
        // Arrange
        FailureReason reason = new FailureReason.AgentKilled(9);

        // Act
        string summary = reason.Summary;

        // Assert
        summary.ShouldBe("Worker's agent was killed by signal 9 from inside the container");
    }

    [Fact]
    public void WhenSerialized_ContainsAgentKilledDiscriminator()
    {
        // Arrange
        FailureReason reason = new FailureReason.AgentKilled(15);

        // Act
        string json = JsonSerializer.Serialize(reason);

        // Assert
        json.ShouldContain(@"""$type"":""agent_killed""");
    }

    [Fact]
    public void WhenRoundTripped_DeserializesAsAgentKilledWithItsSignal()
    {
        // Arrange
        FailureReason original = new FailureReason.AgentKilled(15);

        // Act
        FailureReason? result = JsonSerializer.Deserialize<FailureReason>(JsonSerializer.Serialize(original));

        // Assert
        result.ShouldBe(original);
    }
}
