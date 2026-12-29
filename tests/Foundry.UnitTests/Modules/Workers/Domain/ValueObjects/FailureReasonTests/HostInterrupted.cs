using System.Text.Json;

using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.FailureReasonTests;

public sealed class HostInterrupted
{
    [Fact]
    public void CategoryToken_IsHostInterrupted()
    {
        // Arrange
        FailureReason reason = new FailureReason.HostInterrupted();

        // Act
        string token = reason.CategoryToken;

        // Assert
        token.ShouldBe("host_interrupted");
    }

    [Fact]
    public void Summary_SaysTheHostOrDockerStoppedDuringTheRun()
    {
        // Arrange
        FailureReason reason = new FailureReason.HostInterrupted();

        // Act
        string summary = reason.Summary;

        // Assert
        summary.ShouldBe("The host or Docker stopped while the run was in progress");
    }

    [Fact]
    public void WhenSerialized_ContainsHostInterruptedDiscriminator()
    {
        // Arrange
        FailureReason reason = new FailureReason.HostInterrupted();

        // Act
        string json = JsonSerializer.Serialize(reason);

        // Assert
        json.ShouldContain(@"""$type"":""host_interrupted""");
    }

    [Fact]
    public void WhenRoundTripped_DeserializesAsHostInterrupted()
    {
        // Arrange
        FailureReason original = new FailureReason.HostInterrupted();

        // Act
        FailureReason? result = JsonSerializer.Deserialize<FailureReason>(JsonSerializer.Serialize(original));

        // Assert
        result.ShouldBe(original);
    }
}
