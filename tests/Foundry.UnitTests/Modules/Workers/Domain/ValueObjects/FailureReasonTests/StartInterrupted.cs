using System.Text.Json;

using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.FailureReasonTests;

public sealed class StartInterrupted
{
    private const string Message = "The run's start was interrupted (host restart, starter error or start deadline).";

    [Fact]
    public void CategoryToken_IsStartInterrupted()
    {
        // Arrange
        FailureReason reason = new FailureReason.StartInterrupted(Message);

        // Act
        string token = reason.CategoryToken;

        // Assert
        token.ShouldBe("start_interrupted");
    }

    [Fact]
    public void Summary_IsTheMessageUnchanged()
    {
        // Arrange
        FailureReason reason = new FailureReason.StartInterrupted(Message);

        // Act
        string summary = reason.Summary;

        // Assert
        summary.ShouldBe(Message);
    }

    [Fact]
    public void WhenSerialized_ContainsStartInterruptedDiscriminator()
    {
        // Arrange
        FailureReason reason = new FailureReason.StartInterrupted(Message);

        // Act
        string json = JsonSerializer.Serialize(reason);

        // Assert
        json.ShouldContain(@"""$type"":""start_interrupted""");
    }

    [Fact]
    public void WhenRoundTripped_DeserializesAsStartInterruptedWithItsMessage()
    {
        // Arrange
        FailureReason original = new FailureReason.StartInterrupted(Message);

        // Act
        FailureReason? result = JsonSerializer.Deserialize<FailureReason>(JsonSerializer.Serialize(original));

        // Assert
        result.ShouldBe(original);
    }
}
