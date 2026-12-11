using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.PendingPostmortemQueriesTests;

public sealed class GetWaitingPostmortemsAsync : IAsyncDisposable
{
    private static readonly DateTimeOffset RequestedAt = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public GetWaitingPostmortemsAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _dbContext = new FoundryDbContext(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);
        _dbContext.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WhenAPostmortemWaits_ReturnsItsIssueAndRequestTime()
    {
        // Arrange
        IssueId issueId = IssueId.From(Guid.NewGuid());
        await SeedAsync(PendingPostmortem.Request(Guid.NewGuid(), issueId, RequestedAt));

        // Act
        IReadOnlyList<WaitingPostmortem> waiting = await new PendingPostmortemQueries(_dbContext, new NullGlobalSettingsQueries(true))
            .GetWaitingPostmortemsAsync(TestContext.Current.CancellationToken);

        // Assert
        waiting.ShouldHaveSingleItem().ShouldBe(new WaitingPostmortem(issueId.Value, RequestedAt));
    }

    [Fact]
    public async Task WhenSelfImprovementIsOff_ReturnsNone()
    {
        // Arrange
        await SeedAsync(PendingPostmortem.Request(Guid.NewGuid(), IssueId.From(Guid.NewGuid()), RequestedAt));

        // Act
        IReadOnlyList<WaitingPostmortem> waiting = await new PendingPostmortemQueries(_dbContext, new NullGlobalSettingsQueries(false))
            .GetWaitingPostmortemsAsync(TestContext.Current.CancellationToken);

        // Assert
        waiting.ShouldBeEmpty();
    }

    private async Task SeedAsync(PendingPostmortem pending)
    {
        _dbContext.Set<PendingPostmortem>().Add(pending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
    }
}
