using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.Retrospectives;

/// <summary>An in-memory database holding audits, their packets and suggestions, for the retrospective handler tests.</summary>
public abstract class RetrospectiveDatabase : IAsyncDisposable
{
    protected static readonly DateTimeOffset OpenedAt = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;

    protected RetrospectiveDatabase()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();
    }

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    protected FoundryDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);

    /// <summary>Stores a running audit whose packet holds <paramref name="entries"/> and whose input lists the given ids.</summary>
    private protected async Task<Audit> OpenAuditAsync(
        IReadOnlyList<MetricEntry>? entries = null,
        IReadOnlyList<Guid>? suggestionIds = null,
        IReadOnlyList<Guid>? repositoryIds = null,
        Guid? sourceRepositoryId = null)
    {
        AuditId auditId = AuditId.New();
        MetricsPacket packet = MetricsPacket.Assemble(auditId.Value, OpenedAt.AddDays(-30), OpenedAt, entries ?? [], OpenedAt);
        Audit audit = Audit.Open(
            auditId,
            packet.Id,
            new AuditInput(
                "{\"open\":[]}",
                "[]",
                null,
                null,
                suggestionIds ?? [],
                repositoryIds ?? [],
                sourceRepositoryId,
                sourceRepositoryId is null ? SourceUnavailableReasons.RepositoryUnset : null),
            OpenedAt);

        await using FoundryDbContext dbContext = CreateDbContext();
        dbContext.Set<MetricsPacket>().Add(packet);
        dbContext.Set<Audit>().Add(audit);
        await dbContext.SaveChangesAsync(Ct);
        return audit;
    }

    private protected async Task StoreAsync(params Suggestion[] suggestions)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        dbContext.Set<Suggestion>().AddRange(suggestions);
        await dbContext.SaveChangesAsync(Ct);
    }

    private protected async Task<Audit> ReadAuditAsync(AuditId id)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        return await dbContext.Set<Audit>().AsNoTracking().SingleAsync(a => a.Id == id, Ct);
    }

    private protected async Task<List<Suggestion>> ReadSuggestionsAsync()
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        return await dbContext.Set<Suggestion>().AsNoTracking().ToListAsync(Ct);
    }

    private protected sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
