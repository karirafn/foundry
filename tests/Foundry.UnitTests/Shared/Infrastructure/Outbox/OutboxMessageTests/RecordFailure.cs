using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared.Infrastructure.Outbox;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Infrastructure.Outbox.OutboxMessageTests;

public sealed class RecordFailure
{
    [Fact]
    public void WhenRecordFailureCalled_AttemptsIncrementsByOne()
    {
        // Arrange
        OutboxMessage message = OutboxMessage.Create(MakeEvent(), DateTimeOffset.UtcNow);

        // Act
        message.RecordFailure("Connection refused", Now, Options);

        // Assert
        message.Attempts.ShouldBe(1);
    }

    [Fact]
    public void WhenRecordFailureCalledTwice_AttemptsEqualsTwo()
    {
        // Arrange
        OutboxMessage message = OutboxMessage.Create(MakeEvent(), DateTimeOffset.UtcNow);

        // Act
        message.RecordFailure("first error", Now, Options);
        message.RecordFailure("second error", Now, Options);

        // Assert
        message.Attempts.ShouldBe(2);
    }

    [Fact]
    public void WhenRecordFailureCalled_SetsErrorToProvidedMessage()
    {
        // Arrange
        OutboxMessage message = OutboxMessage.Create(MakeEvent(), DateTimeOffset.UtcNow);
        string error = "Handler threw NullReferenceException";

        // Act
        message.RecordFailure(error, Now, Options);

        // Assert
        message.Error.ShouldBe(error);
    }

    [Fact]
    public void WhenRecordFailureCalledTwice_ErrorReflectsSecondMessage()
    {
        // Arrange
        OutboxMessage message = OutboxMessage.Create(MakeEvent(), DateTimeOffset.UtcNow);

        // Act
        message.RecordFailure("first error", Now, Options);
        message.RecordFailure("second error", Now, Options);

        // Assert
        message.Error.ShouldBe("second error");
    }

    [Fact]
    public void WhenRecordFailureCalled_ProcessedAtRemainsNull()
    {
        // Arrange
        OutboxMessage message = OutboxMessage.Create(MakeEvent(), DateTimeOffset.UtcNow);

        // Act
        message.RecordFailure("some error", Now, Options);

        // Assert
        message.ProcessedAt.ShouldBeNull();
    }

    [Fact]
    public void WhenErrorExceedsMaxLength_TruncatesToMaxLength()
    {
        // Arrange
        OutboxMessage message = OutboxMessage.Create(MakeEvent(), DateTimeOffset.UtcNow);
        string longError = new('x', 2001);

        // Act
        message.RecordFailure(longError, Now, Options);

        // Assert
        message.Error.ShouldNotBeNull();
        message.Error.Length.ShouldBe(2000);
    }

    [Fact]
    public void WhenErrorIsExactlyMaxLength_StoresUnchanged()
    {
        // Arrange
        OutboxMessage message = OutboxMessage.Create(MakeEvent(), DateTimeOffset.UtcNow);
        string exactError = new('x', 2000);

        // Act
        message.RecordFailure(exactError, Now, Options);

        // Assert
        message.Error.ShouldBe(exactError);
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(4, 40)]
    [InlineData(5, 80)]
    [InlineData(6, 160)]
    [InlineData(7, 300)]
    [InlineData(8, 300)]
    [InlineData(9, 300)]
    public void WhenFailedForTheNthTime_NextAttemptIsDueAfterTheDoublingDelayCappedAtFiveMinutes(int failures, int expectedDelaySeconds)
    {
        // Arrange
        OutboxMessage message = OutboxMessage.Create(MakeEvent(), Now);
        for (int i = 1; i < failures; i++)
        {
            message.RecordFailure("earlier", Now.AddMinutes(-30), Options);
        }

        // Act
        message.RecordFailure("latest", Now, Options);

        // Assert
        message.NextAttemptAt.ShouldBe(Now.AddSeconds(expectedDelaySeconds));
    }

    [Fact]
    public void WhenFailedFarMoreTimesThanTheCapNeeds_DelayStaysAtTheCap()
    {
        // Arrange
        OutboxMessage message = OutboxMessage.Create(MakeEvent(), Now);
        for (int i = 1; i < 100; i++)
        {
            message.RecordFailure("earlier", Now, Options);
        }

        // Act
        message.RecordFailure("latest", Now, Options);

        // Assert
        message.NextAttemptAt.ShouldBe(Now.AddMinutes(5));
    }

    [Fact]
    public void WhenCreated_NextAttemptAtIsNull()
    {
        // Act
        OutboxMessage message = OutboxMessage.Create(MakeEvent(), Now);

        // Assert
        message.NextAttemptAt.ShouldBeNull();
    }

    [Fact]
    public void WhenMarkedPublishedAfterAFailure_NextAttemptAtIsKept()
    {
        // Arrange
        OutboxMessage message = OutboxMessage.Create(MakeEvent(), Now);
        message.RecordFailure("first", Now, Options);

        // Act
        message.MarkPublished(Now.AddSeconds(10));

        // Assert
        message.NextAttemptAt.ShouldBe(Now.AddSeconds(5));
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private static readonly OutboxOptions Options = new();

    private static IssueDetected MakeEvent() =>
        new(
            MonitoredRepositoryId.From(Guid.NewGuid()),
            1,
            "Title",
            "user",
            "https://github.com/org/repo/issues/1",
            ["bug"],
            "claude",
            DateTimeOffset.UtcNow);
}
