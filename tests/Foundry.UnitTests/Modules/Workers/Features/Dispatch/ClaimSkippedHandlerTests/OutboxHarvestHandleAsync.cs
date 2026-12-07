using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Features.Activity;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Improvement;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.ClaimSkippedHandlerTests;

/// <summary>
/// Verifies that a started retrospective's claim event is written to the outbox by the same save that removes its
/// waiting request and inserts its run.
/// </summary>
public sealed class OutboxHarvestHandleAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _serviceProvider;

    public OutboxHarvestHandleAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        ServiceCollection services = new();
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IntegrationEventCollector>();
        services.AddScoped<OutboxSaveChangesInterceptor>();
        services.AddScoped<IIntegrationEventDispatcher, OutboxIntegrationEventDispatcher>();
        services.AddDbContext<FoundryDbContext>((sp, options) =>
        {
            options.UseSqlite(_connection);
            options.AddInterceptors(sp.GetRequiredService<OutboxSaveChangesInterceptor>());
        });
        _serviceProvider = services.BuildServiceProvider();

        using IServiceScope scope = _serviceProvider.CreateScope();
        scope.ServiceProvider.GetRequiredService<FoundryDbContext>().Database.EnsureCreated();
    }

    public async ValueTask DisposeAsync()
    {
        await _serviceProvider.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WhenARetrospectiveStarts_ItsClaimCommitsWithTheRunInOneSave()
    {
        // Arrange
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        WorkerRunId workerRunId = WorkerRunId.New();
        Guid auditId = Guid.NewGuid();
        dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        dbContext.Set<PendingRetrospective>().Add(PendingRetrospective.Request(auditId, DateTimeOffset.UtcNow));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        dbContext.ChangeTracker.Clear();

        int saves = 0;
        dbContext.SavedChanges += (_, _) => saves++;

        ClaimSkippedHandler sut = new(
            dbContext,
            new NoFinishedIssueQueries(),
            new NullGlobalSettingsQueries(true),
            new NullDispatchPauseQueries(),
            new EveryRepositoryEligibleQuery(),
            new NullRetrospectiveInputQueries(),
            StubWorkerRoleCatalogStore.Empty(),
            new WorkerRunStartSignal(),
            new AgentActivityReconcileSignal(),
            scope.ServiceProvider.GetRequiredService<IIntegrationEventDispatcher>(),
            TimeProvider.System,
            NullLogger<ClaimSkippedHandler>.Instance);

        // Act
        await sut.HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);

        // Assert
        dbContext.ChangeTracker.Clear();
        List<OutboxMessage> messages = await dbContext.Set<OutboxMessage>().ToListAsync(TestContext.Current.CancellationToken);
        dbContext.ShouldSatisfyAllConditions(
            () => saves.ShouldBe(1),
            () => messages.ShouldHaveSingleItem().Type.ShouldContain(nameof(RetrospectiveRunClaimed)),
            () => messages.Single().Payload.ShouldContain(auditId.ToString()),
            () => dbContext.Set<PendingRetrospective>().Any().ShouldBeFalse(),
            () => dbContext.Set<StartingRun>().Single().Id.ShouldBe(workerRunId));
    }

    private sealed class NoFinishedIssueQueries : IFinishedIssueQueries
    {
        public Task<FinishedIssueDispatch?> GetFinishedIssueAsync(IssueId issueId, CancellationToken cancellationToken) =>
            Task.FromResult<FinishedIssueDispatch?>(null);
    }
}
