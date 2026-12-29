using Foundry.Shared.Infrastructure.Outbox;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Infrastructure.Outbox.OutboxDeadLetterNotificationTests;

public sealed class Message
{
    [Fact]
    public void WhenThereAreNoDeadLetters_ReturnsNull()
    {
        // Act
        string? message = OutboxDeadLetterNotification.Message([]);

        // Assert
        message.ShouldBeNull();
    }

    [Fact]
    public void WhenThereIsOneDeadLetter_UsesTheSingular()
    {
        // Act
        string? message = OutboxDeadLetterNotification.Message(
        [
            new OutboxDeadLetterCount("Foundry.Modules.Monitoring.Contracts.IssueDetected", 1),
        ]);

        // Assert
        message.ShouldBe("1 internal event could not be delivered: IssueDetected (1).");
    }

    [Fact]
    public void WhenTypesHaveDifferentCounts_NamesTheShortTypesMostFrequentFirst()
    {
        // Act
        string? message = OutboxDeadLetterNotification.Message(
        [
            new OutboxDeadLetterCount("A.Few", 1),
            new OutboxDeadLetterCount("A.Many", 3),
            new OutboxDeadLetterCount("A.Some", 2),
        ]);

        // Assert
        message.ShouldBe("6 internal events could not be delivered: Many (3), Some (2), Few (1).");
    }

    [Fact]
    public void WhenCountsTie_OrdersByShortNameOrdinal()
    {
        // Act
        string? message = OutboxDeadLetterNotification.Message(
        [
            new OutboxDeadLetterCount("X.b", 2),
            new OutboxDeadLetterCount("X.B", 2),
            new OutboxDeadLetterCount("X.A", 2),
        ]);

        // Assert
        message.ShouldBe("6 internal events could not be delivered: A (2), B (2), b (2).");
    }

    [Fact]
    public void WhenANestedTypeIsNamed_UsesThePartAfterThePlus()
    {
        // Act
        string? message = OutboxDeadLetterNotification.Message(
        [
            new OutboxDeadLetterCount("Foundry.Outer+Inner", 2),
        ]);

        // Assert
        message.ShouldBe("2 internal events could not be delivered: Inner (2).");
    }

    [Fact]
    public void WhenTwoNamespacesShareAShortName_MergesThem()
    {
        // Act
        string? message = OutboxDeadLetterNotification.Message(
        [
            new OutboxDeadLetterCount("One.Same", 1),
            new OutboxDeadLetterCount("Two.Same", 2),
        ]);

        // Assert
        message.ShouldBe("3 internal events could not be delivered: Same (3).");
    }

    [Fact]
    public void WhenThereAreFourTypes_NamesThreeAndOneMoreType()
    {
        // Act
        string? message = OutboxDeadLetterNotification.Message(
        [
            new OutboxDeadLetterCount("N.A", 4),
            new OutboxDeadLetterCount("N.B", 3),
            new OutboxDeadLetterCount("N.C", 2),
            new OutboxDeadLetterCount("N.D", 1),
        ]);

        // Assert
        message.ShouldBe("10 internal events could not be delivered: A (4), B (3), C (2) and 1 more type.");
    }

    [Fact]
    public void WhenThereAreFiveTypes_NamesThreeAndTwoMoreTypes()
    {
        // Act
        string? message = OutboxDeadLetterNotification.Message(
        [
            new OutboxDeadLetterCount("N.A", 5),
            new OutboxDeadLetterCount("N.B", 4),
            new OutboxDeadLetterCount("N.C", 3),
            new OutboxDeadLetterCount("N.D", 2),
            new OutboxDeadLetterCount("N.E", 1),
        ]);

        // Assert
        message.ShouldBe("15 internal events could not be delivered: A (5), B (4), C (3) and 2 more types.");
    }

    [Fact]
    public void WhenThereAreDeadLetters_TheNotificationIsActiveWithTheMessage()
    {
        // Act
        Foundry.Shared.SystemNotification notification = OutboxDeadLetterNotification.Notification(
        [
            new OutboxDeadLetterCount("N.A", 1),
        ]);

        // Assert
        notification.ShouldBe(new Foundry.Shared.SystemNotification(
            "dead-letters",
            true,
            "1 internal event could not be delivered: A (1)."));
    }

    [Fact]
    public void WhenThereAreNoDeadLetters_TheNotificationIsInactiveWithAnEmptyMessage()
    {
        // Act
        Foundry.Shared.SystemNotification notification = OutboxDeadLetterNotification.Notification([]);

        // Assert
        notification.ShouldBe(new Foundry.Shared.SystemNotification("dead-letters", false, string.Empty));
    }
}
