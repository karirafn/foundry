using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Retrospectives;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Retrospectives.RetrospectiveRequestedHandlerTests;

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
    public async Task WhenARequestArrives_StoresItWaitingUnderItsAuditId()
    {
        // Arrange
        RetrospectiveRequested @event = new(Guid.NewGuid());
        RetrospectiveRequestedHandler sut = new(_dbContext, TimeProvider.System);

        // Act
        await sut.HandleAsync(@event, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        PendingRetrospective pending = await _dbContext.Set<PendingRetrospective>().SingleAsync(TestContext.Current.CancellationToken);
        pending.AuditId.ShouldBe(@event.AuditId);
    }

    [Fact]
    public async Task WhenTheSameRequestIsDeliveredTwice_KeepsOneWaitingRequest()
    {
        // Arrange
        RetrospectiveRequested @event = new(Guid.NewGuid());
        await new RetrospectiveRequestedHandler(_dbContext, TimeProvider.System).HandleAsync(@event, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await new RetrospectiveRequestedHandler(_dbContext, TimeProvider.System).HandleAsync(@event, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        (await _dbContext.Set<PendingRetrospective>().CountAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
    }

    [Fact]
    public async Task WhenTheAuditsRunHasAlreadyBegun_StoresNoWaitingRequest()
    {
        // Arrange
        Guid auditId = Guid.NewGuid();
        _dbContext.Set<WorkerRun>().Add(StartingRun.BeginWithoutIssue(
            auditId,
            WorkerRunId.New(),
            WorkerRole.Retrospective,
            "image:tag",
            new RunModel(demand: null, string.Empty, string.Empty),
            foundryCommit: null));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        RetrospectiveRequestedHandler sut = new(_dbContext, TimeProvider.System);

        // Act
        await sut.HandleAsync(new RetrospectiveRequested(auditId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        (await _dbContext.Set<PendingRetrospective>().AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
    }
}
