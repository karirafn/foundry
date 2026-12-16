using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.Vetting;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Vetting.SuggestionVettingRequestedHandlerTests;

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
    public async Task WhenARequestArrives_StoresItWaitingUnderItsSuggestionAndRound()
    {
        // Arrange
        SuggestionVettingRequested @event = new(Guid.NewGuid(), Guid.NewGuid(), Round: 1);
        SuggestionVettingRequestedHandler sut = new(_dbContext, TimeProvider.System);

        // Act
        await sut.HandleAsync(@event, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        PendingVetting pending = await _dbContext.Set<PendingVetting>().SingleAsync(TestContext.Current.CancellationToken);
        pending.SuggestionId.ShouldBe(@event.SuggestionId);
        pending.Round.ShouldBe(1);
        pending.VettingId.ShouldBe(@event.VettingId);
        pending.WorkerRunId.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTheSameSuggestionAndRoundIsAlreadyWaiting_KeepsTheFirstRequest()
    {
        // Arrange
        Guid suggestionId = Guid.NewGuid();
        SuggestionVettingRequested first = new(suggestionId, Guid.NewGuid(), Round: 0);
        await new SuggestionVettingRequestedHandler(_dbContext, TimeProvider.System).HandleAsync(first, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await new SuggestionVettingRequestedHandler(_dbContext, TimeProvider.System)
            .HandleAsync(new SuggestionVettingRequested(suggestionId, Guid.NewGuid(), Round: 0), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        PendingVetting pending = await _dbContext.Set<PendingVetting>().SingleAsync(TestContext.Current.CancellationToken);
        pending.VettingId.ShouldBe(first.VettingId);
    }

    [Fact]
    public async Task WhenTheSameSuggestionAndRoundIsRunning_StoresNoSecondRequest()
    {
        // Arrange
        Guid suggestionId = Guid.NewGuid();
        PendingVetting running = PendingVetting.Request(suggestionId, 0, Guid.NewGuid(), DateTimeOffset.UtcNow);
        running.Start(WorkerRunId.New());
        _dbContext.Set<PendingVetting>().Add(running);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await new SuggestionVettingRequestedHandler(_dbContext, TimeProvider.System)
            .HandleAsync(new SuggestionVettingRequested(suggestionId, Guid.NewGuid(), Round: 0), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        PendingVetting pending = await _dbContext.Set<PendingVetting>().SingleAsync(TestContext.Current.CancellationToken);
        pending.WorkerRunId.ShouldBe(running.WorkerRunId);
    }

    [Fact]
    public async Task WhenTheNextRoundIsRequested_StoresItBesideTheEarlierRound()
    {
        // Arrange
        Guid suggestionId = Guid.NewGuid();
        await new SuggestionVettingRequestedHandler(_dbContext, TimeProvider.System)
            .HandleAsync(new SuggestionVettingRequested(suggestionId, Guid.NewGuid(), Round: 0), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await new SuggestionVettingRequestedHandler(_dbContext, TimeProvider.System)
            .HandleAsync(new SuggestionVettingRequested(suggestionId, Guid.NewGuid(), Round: 1), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        List<int> rounds = await _dbContext.Set<PendingVetting>().Select(p => p.Round).OrderBy(r => r).ToListAsync(TestContext.Current.CancellationToken);
        rounds.ShouldBe([0, 1]);
    }
}
