using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Xunit;

namespace Foundry.UnitTests.Shared.Infrastructure.Outbox.OutboxDeadLetterCommandsTests;

/// <summary>An in-memory SQLite outbox table, with the commands under test reading and writing it.</summary>
internal sealed class DeadLetterScene : IDisposable
{
    public static readonly OutboxOptions Options = new();

    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;

    public DeadLetterScene()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext dbContext = NewContext();
        dbContext.Database.EnsureCreated();
    }

    public CapturingLogger<OutboxDeadLetterCommands> Logger { get; } = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _connection.Dispose();

    public async Task<int> ReplayAsync()
    {
        await using FoundryDbContext dbContext = NewContext();
        return await new OutboxDeadLetterCommands(dbContext, Options, Logger).ReplayAsync(Ct);
    }

    public async Task<int> DiscardAsync()
    {
        await using FoundryDbContext dbContext = NewContext();
        return await new OutboxDeadLetterCommands(dbContext, Options, Logger).DiscardAsync(Ct);
    }

    public async Task<OutboxMessage> SeedAsync(
        string name,
        int failures,
        bool publish = false,
        DateTimeOffset? occurredAt = null,
        string error = "Boom")
    {
        OutboxMessage message = OutboxMessage.Create(new DeadLetterCommandProbeEvent(name), occurredAt ?? Now);
        for (int attempt = 0; attempt < failures; attempt++)
        {
            message.RecordFailure(error, Now, Options);
        }

        if (publish)
        {
            message.MarkPublished(Now);
        }

        await using FoundryDbContext dbContext = NewContext();
        dbContext.Set<OutboxMessage>().Add(message);
        await dbContext.SaveChangesAsync(Ct);
        return message;
    }

    public async Task<OutboxMessage?> FindAsync(Guid id)
    {
        await using FoundryDbContext dbContext = NewContext();
        return await dbContext.Set<OutboxMessage>().AsNoTracking().SingleOrDefaultAsync(m => m.Id == id, Ct);
    }

    private FoundryDbContext NewContext() =>
        new(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);
}

internal sealed record DeadLetterCommandProbeEvent(string Name) : IIntegrationEvent;
