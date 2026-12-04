using Foundry.Modules.Improvement.Domain.Postmortems;
using Foundry.Modules.Improvement.Features.Postmortems;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.Postmortems;

/// <summary>An in-memory database holding postmortem records, for the postmortem handler tests.</summary>
public abstract class PostmortemDatabase : IAsyncDisposable
{
    protected static readonly DateTimeOffset FinishedAt = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;

    protected PostmortemDatabase()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();
    }

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected CapturingIntegrationEventDispatcher Dispatcher { get; } = new();

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    protected FoundryDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);

    private protected PostmortemRecords RecordsFor(DbContext dbContext) => new(dbContext, Dispatcher);

    /// <summary>Stores a requested record and moves it through <paramref name="moves"/>; the changes it raised are dropped.</summary>
    private protected async Task<Postmortem> StoreAsync(Guid issueId, Guid transitionId, params Action<Postmortem>[] moves)
    {
        Postmortem postmortem = Postmortem.Request(PostmortemId.New(), issueId, transitionId, FinishedAt);

        foreach (Action<Postmortem> move in moves)
        {
            move(postmortem);
        }

        postmortem.ClearIntegrationEvents();

        await using FoundryDbContext dbContext = CreateDbContext();
        dbContext.Set<Postmortem>().Add(postmortem);
        await dbContext.SaveChangesAsync(Ct);
        return postmortem;
    }

    private protected async Task<List<Postmortem>> ReadAllAsync()
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        return await dbContext.Set<Postmortem>().AsNoTracking().ToListAsync(Ct);
    }

    private protected async Task<Postmortem> ReadAsync(PostmortemId id)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        return await dbContext.Set<Postmortem>().AsNoTracking().SingleAsync(p => p.Id == id, Ct);
    }

    private protected sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
