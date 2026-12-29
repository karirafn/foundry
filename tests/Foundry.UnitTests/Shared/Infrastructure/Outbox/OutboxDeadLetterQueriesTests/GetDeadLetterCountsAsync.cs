using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Infrastructure.Outbox.OutboxDeadLetterQueriesTests;

public sealed class GetDeadLetterCountsAsync : IDisposable
{
    private static readonly OutboxOptions Options = new();

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public GetDeadLetterCountsAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        _dbContext = new FoundryDbContext(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);
        _dbContext.Database.EnsureCreated();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task WhenUnprocessedRowsReachedTheMaximumAttempts_CountsThemByFullTypeNameWithoutAssembly()
    {
        // Arrange
        await SeedAsync(new DeadLetterProbeEvent("a"), failures: Options.MaxAttempts);
        await SeedAsync(new DeadLetterProbeEvent("b"), failures: Options.MaxAttempts);
        await SeedAsync(new OtherDeadLetterProbeEvent("c"), failures: Options.MaxAttempts);

        // Act
        IReadOnlyList<OutboxDeadLetterCount> counts = await Queries().GetDeadLetterCountsAsync(Ct);

        // Assert
        counts.OrderBy(c => c.EventType, StringComparer.Ordinal).ShouldBe(
        [
            new OutboxDeadLetterCount(typeof(DeadLetterProbeEvent).FullName!, 2),
            new OutboxDeadLetterCount(typeof(OtherDeadLetterProbeEvent).FullName!, 1),
        ]);
    }

    [Fact]
    public async Task WhenARowFailedFewerTimesThanTheMaximum_DoesNotCountIt()
    {
        // Arrange
        await SeedAsync(new DeadLetterProbeEvent("retrying"), failures: Options.MaxAttempts - 1);

        // Act
        IReadOnlyList<OutboxDeadLetterCount> counts = await Queries().GetDeadLetterCountsAsync(Ct);

        // Assert
        counts.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenARowWasPublishedAfterFailing_DoesNotCountIt()
    {
        // Arrange
        await SeedAsync(new DeadLetterProbeEvent("published"), failures: Options.MaxAttempts, publish: true);

        // Act
        IReadOnlyList<OutboxDeadLetterCount> counts = await Queries().GetDeadLetterCountsAsync(Ct);

        // Assert
        counts.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenARowFailedMoreTimesThanTheMaximum_CountsIt()
    {
        // Arrange
        await SeedAsync(new DeadLetterProbeEvent("over"), failures: Options.MaxAttempts + 1);

        // Act
        IReadOnlyList<OutboxDeadLetterCount> counts = await Queries().GetDeadLetterCountsAsync(Ct);

        // Assert
        counts.ShouldBe([new OutboxDeadLetterCount(typeof(DeadLetterProbeEvent).FullName!, 1)]);
    }

    [Fact]
    public async Task WhenADeadLetterIsOld_StillCountsIt()
    {
        // Arrange
        await SeedAsync(new DeadLetterProbeEvent("old"), failures: Options.MaxAttempts, occurredAt: DateTimeOffset.UtcNow.AddYears(-2));

        // Act
        IReadOnlyList<OutboxDeadLetterCount> counts = await Queries().GetDeadLetterCountsAsync(Ct);

        // Assert
        counts.ShouldBe([new OutboxDeadLetterCount(typeof(DeadLetterProbeEvent).FullName!, 1)]);
    }

    private OutboxDeadLetterQueries Queries() => new(_dbContext, Options);

    private async Task SeedAsync(IIntegrationEvent @event, int failures, bool publish = false, DateTimeOffset? occurredAt = null)
    {
        OutboxMessage message = OutboxMessage.Create(@event, occurredAt ?? DateTimeOffset.UtcNow);
        for (int attempt = 0; attempt < failures; attempt++)
        {
            message.RecordFailure("An error occurred while saving the entity changes.", DateTimeOffset.UtcNow, Options);
        }

        if (publish)
        {
            message.MarkPublished(DateTimeOffset.UtcNow);
        }

        _dbContext.Set<OutboxMessage>().Add(message);
        await _dbContext.SaveChangesAsync(Ct);
    }
}

internal sealed record DeadLetterProbeEvent(string Name) : IIntegrationEvent;

internal sealed record OtherDeadLetterProbeEvent(string Name) : IIntegrationEvent;
