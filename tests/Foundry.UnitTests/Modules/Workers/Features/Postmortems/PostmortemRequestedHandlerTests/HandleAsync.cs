using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.Postmortems;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Postmortems.PostmortemRequestedHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public HandleAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WhenARequestArrives_StoresItWaitingUnderItsTransitionId()
    {
        // Arrange
        PostmortemRequested @event = new(Guid.NewGuid(), Guid.NewGuid());
        PostmortemRequestedHandler sut = new(_dbContext, TimeProvider.System);

        // Act
        await sut.HandleAsync(@event, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        PendingPostmortem pending = await _dbContext.Set<PendingPostmortem>().SingleAsync(TestContext.Current.CancellationToken);
        pending.TransitionId.ShouldBe(@event.TransitionId);
        pending.IssueId.Value.ShouldBe(@event.IssueId);
    }

    [Fact]
    public async Task WhenTheSameRequestIsDeliveredTwice_KeepsOneWaitingRequest()
    {
        // Arrange
        PostmortemRequested @event = new(Guid.NewGuid(), Guid.NewGuid());
        await new PostmortemRequestedHandler(_dbContext, TimeProvider.System).HandleAsync(@event, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await new PostmortemRequestedHandler(_dbContext, TimeProvider.System).HandleAsync(@event, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        (await _dbContext.Set<PendingPostmortem>().CountAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
    }
}
