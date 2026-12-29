using Foundry.Shared.Infrastructure.Outbox;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Infrastructure.Outbox.OutboxDeadLetterCommandsTests;

public sealed class ReplayAsync : IDisposable
{
    private readonly DeadLetterScene _scene = new();

    public void Dispose() => _scene.Dispose();

    [Fact]
    public async Task WhenDeadLettersExist_ResetsTheirAttemptsAndNextAttemptTime()
    {
        // Arrange
        OutboxMessage dead = await _scene.SeedAsync("dead", failures: DeadLetterScene.Options.MaxAttempts);

        // Act
        await _scene.ReplayAsync();

        // Assert
        OutboxMessage? stored = await _scene.FindAsync(dead.Id);
        stored.ShouldNotBeNull();
        stored.Attempts.ShouldBe(0);
        stored.NextAttemptAt.ShouldBeNull();
    }

    [Fact]
    public async Task WhenDeadLettersExist_ReturnsTheNumberOfRows()
    {
        // Arrange
        await _scene.SeedAsync("a", failures: DeadLetterScene.Options.MaxAttempts);
        await _scene.SeedAsync("b", failures: DeadLetterScene.Options.MaxAttempts + 1);

        // Act
        int replayed = await _scene.ReplayAsync();

        // Assert
        replayed.ShouldBe(2);
    }

    [Fact]
    public async Task WhenNoDeadLetterExists_ReturnsZero()
    {
        // Act
        int replayed = await _scene.ReplayAsync();

        // Assert
        replayed.ShouldBe(0);
    }

    [Fact]
    public async Task WhenARowStillHasAttemptsLeft_LeavesItWaiting()
    {
        // Arrange
        OutboxMessage waiting = await _scene.SeedAsync("waiting", failures: DeadLetterScene.Options.MaxAttempts - 1);

        // Act
        int replayed = await _scene.ReplayAsync();

        // Assert
        replayed.ShouldBe(0);
        OutboxMessage? stored = await _scene.FindAsync(waiting.Id);
        stored.ShouldNotBeNull();
        stored.Attempts.ShouldBe(DeadLetterScene.Options.MaxAttempts - 1);
        stored.NextAttemptAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenARowWasPublished_LeavesIt()
    {
        // Arrange
        OutboxMessage published = await _scene.SeedAsync("published", failures: DeadLetterScene.Options.MaxAttempts, publish: true);

        // Act
        int replayed = await _scene.ReplayAsync();

        // Assert
        replayed.ShouldBe(0);
        OutboxMessage? stored = await _scene.FindAsync(published.Id);
        stored.ShouldNotBeNull();
        stored.Attempts.ShouldBe(DeadLetterScene.Options.MaxAttempts);
    }

    [Fact]
    public async Task WhenReplayedTwice_TheSecondFindsNothing()
    {
        // Arrange
        await _scene.SeedAsync("dead", failures: DeadLetterScene.Options.MaxAttempts);
        await _scene.ReplayAsync();

        // Act
        int replayed = await _scene.ReplayAsync();

        // Assert
        replayed.ShouldBe(0);
    }
}
