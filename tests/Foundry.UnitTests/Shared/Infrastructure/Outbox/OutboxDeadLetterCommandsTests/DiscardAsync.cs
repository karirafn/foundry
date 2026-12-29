using Foundry.Shared.Infrastructure.Outbox;

using Microsoft.Extensions.Logging;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Infrastructure.Outbox.OutboxDeadLetterCommandsTests;

public sealed class DiscardAsync : IDisposable
{
    private readonly DeadLetterScene _scene = new();

    public void Dispose() => _scene.Dispose();

    [Fact]
    public async Task WhenDeadLettersExist_DeletesThemAndReturnsTheNumberOfRows()
    {
        // Arrange
        OutboxMessage first = await _scene.SeedAsync("a", failures: DeadLetterScene.Options.MaxAttempts);
        OutboxMessage second = await _scene.SeedAsync("b", failures: DeadLetterScene.Options.MaxAttempts + 1);

        // Act
        int discarded = await _scene.DiscardAsync();

        // Assert
        discarded.ShouldBe(2);
        (await _scene.FindAsync(first.Id)).ShouldBeNull();
        (await _scene.FindAsync(second.Id)).ShouldBeNull();
    }

    [Fact]
    public async Task WhenNoDeadLetterExists_ReturnsZero()
    {
        // Act
        int discarded = await _scene.DiscardAsync();

        // Assert
        discarded.ShouldBe(0);
    }

    [Fact]
    public async Task WhenARowStillHasAttemptsLeft_KeepsIt()
    {
        // Arrange
        OutboxMessage waiting = await _scene.SeedAsync("waiting", failures: DeadLetterScene.Options.MaxAttempts - 1);

        // Act
        int discarded = await _scene.DiscardAsync();

        // Assert
        discarded.ShouldBe(0);
        (await _scene.FindAsync(waiting.Id)).ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenARowWasPublished_KeepsIt()
    {
        // Arrange
        OutboxMessage published = await _scene.SeedAsync("published", failures: DeadLetterScene.Options.MaxAttempts, publish: true);

        // Act
        int discarded = await _scene.DiscardAsync();

        // Assert
        discarded.ShouldBe(0);
        (await _scene.FindAsync(published.Id)).ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenARowIsDiscarded_LogsItsIdTypeTimeAndErrorAtWarning()
    {
        // Arrange
        DateTimeOffset occurredAt = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);
        OutboxMessage dead = await _scene.SeedAsync(
            "secret-payload-value",
            failures: DeadLetterScene.Options.MaxAttempts,
            occurredAt: occurredAt,
            error: "InvalidOperationException: no such issue");

        // Act
        await _scene.DiscardAsync();

        // Assert
        (LogLevel Level, string Message, Exception? _) entry = _scene.Logger.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Message.ShouldContain(dead.Id.ToString());
        entry.Message.ShouldContain(typeof(DeadLetterCommandProbeEvent).FullName!);
        entry.Message.ShouldContain(occurredAt.ToString("O"));
        entry.Message.ShouldContain("InvalidOperationException: no such issue");
    }

    [Fact]
    public async Task WhenARowIsDiscarded_DoesNotLogItsPayload()
    {
        // Arrange
        await _scene.SeedAsync("secret-payload-value", failures: DeadLetterScene.Options.MaxAttempts);

        // Act
        await _scene.DiscardAsync();

        // Assert
        _scene.Logger.Entries.ShouldAllBe(e => !e.Message.Contains("secret-payload-value"));
    }
}
