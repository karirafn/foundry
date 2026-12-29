using Foundry.Shared.Infrastructure.Outbox;
using Foundry.UnitTests.Shared.Infrastructure.Outbox.OutboxDeadLetterQueriesTests;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Infrastructure.Outbox.OutboxMessageTests;

public sealed class Replay
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private static readonly OutboxOptions Options = new();

    [Fact]
    public void WhenReplayed_AttemptsAreZeroAndTheRowIsDueAtOnce()
    {
        // Arrange
        OutboxMessage message = DeadLetter();

        // Act
        message.Replay();

        // Assert
        message.Attempts.ShouldBe(0);
        message.NextAttemptAt.ShouldBeNull();
    }

    [Fact]
    public void WhenReplayed_TheStoredErrorIsKept()
    {
        // Arrange
        OutboxMessage message = DeadLetter();

        // Act
        message.Replay();

        // Assert
        message.Error.ShouldBe("last failure");
    }

    private static OutboxMessage DeadLetter()
    {
        OutboxMessage message = OutboxMessage.Create(new DeadLetterProbeEvent("dead"), Now);
        for (int attempt = 0; attempt < Options.MaxAttempts; attempt++)
        {
            message.RecordFailure("last failure", Now, Options);
        }

        return message;
    }
}
