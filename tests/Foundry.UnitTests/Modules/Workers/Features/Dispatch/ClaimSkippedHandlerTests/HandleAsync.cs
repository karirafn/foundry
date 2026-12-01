using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.ClaimSkippedHandlerTests;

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

    private ClaimSkippedHandler BuildHandler(FinishedIssueDispatch? finished = null, bool selfImprovementEnabled = true)
        => new(
            _dbContext,
            new StubFinishedIssueQueries(finished),
            new NullGlobalSettingsQueries(selfImprovementEnabled),
            StubWorkerRoleCatalogStore.Empty(),
            new WorkerRunStartSignal(),
            NullLogger<ClaimSkippedHandler>.Instance);

    [Fact]
    public async Task WhenReservationExists_DeletesReservation()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        DispatchReservation reservation = new DispatchReservationBuilder()
            .WithWorkerRunId(workerRunId)
            .Build();
        _dbContext.Set<DispatchReservation>().Add(reservation);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        ClaimSkippedHandler sut = BuildHandler();
        ClaimSkipped @event = new(workerRunId);

        // Act
        await sut.HandleAsync(@event, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.Set<DispatchReservation>()
            .Any()
            .ShouldBeFalse();
    }

    [Fact]
    public async Task WhenNoReservationExists_IsNoOpAndDoesNotThrow()
    {
        // Arrange — no reservation seeded (already deleted or never created)
        WorkerRunId workerRunId = WorkerRunId.New();
        ClaimSkippedHandler sut = BuildHandler();
        ClaimSkipped @event = new(workerRunId);

        // Act — must not throw
        await sut.HandleAsync(@event, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert — nothing in the table, no exception
        _dbContext.Set<DispatchReservation>()
            .Any()
            .ShouldBeFalse();
    }

    [Fact]
    public async Task WhenAPostmortemWaits_StartsItUnderTheReservedRunWithoutClaimingTheIssue()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        FinishedIssueDispatch finished = Finished();
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingPostmortem>().Add(PendingPostmortem.Request(Guid.NewGuid(), finished.IssueId, DateTimeOffset.UtcNow));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildHandler(finished).HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        StartingRun run = await _dbContext.Set<StartingRun>().SingleAsync(TestContext.Current.CancellationToken);
        run.Id.ShouldBe(workerRunId);
        run.IssueId.ShouldBe(finished.IssueId);
        run.Role.ShouldBe(WorkerRole.Postmortem);
        run.Claim.ShouldBeNull();
        run.FinishedIssue.ShouldNotBeNull();
        _dbContext.Set<PendingPostmortem>().Any().ShouldBeFalse();
        _dbContext.Set<DispatchReservation>().Any().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenThePostmortemsIssueIsGone_DropsItAndReleasesTheReservation()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingPostmortem>().Add(PendingPostmortem.Request(Guid.NewGuid(), IssueId.From(Guid.NewGuid()), DateTimeOffset.UtcNow));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildHandler(finished: null).HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.Set<WorkerRun>().Any().ShouldBeFalse();
        _dbContext.Set<PendingPostmortem>().Any().ShouldBeFalse();
        _dbContext.Set<DispatchReservation>().Any().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenSelfImprovementIsOff_KeepsThePostmortemWaitingAndReleasesTheReservation()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        FinishedIssueDispatch finished = Finished();
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingPostmortem>().Add(PendingPostmortem.Request(Guid.NewGuid(), finished.IssueId, DateTimeOffset.UtcNow));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildHandler(finished, selfImprovementEnabled: false).HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.Set<WorkerRun>().Any().ShouldBeFalse();
        _dbContext.Set<PendingPostmortem>().Any().ShouldBeTrue();
        _dbContext.Set<DispatchReservation>().Any().ShouldBeFalse();
    }

    private static FinishedIssueDispatch Finished() =>
        new(
            IssueId.From(Guid.NewGuid()),
            7,
            "Title",
            "owner/repo",
            new Uri("https://example.test/owner/repo.git"),
            MonitoredRepositoryId.From(Guid.NewGuid()),
            new WorkerProvider.GitHub(),
            "https://example.test/api/issues/7",
            [],
            [],
            false);

    private sealed class StubFinishedIssueQueries(FinishedIssueDispatch? finished) : IFinishedIssueQueries
    {
        public Task<FinishedIssueDispatch?> GetFinishedIssueAsync(IssueId issueId, CancellationToken cancellationToken) =>
            Task.FromResult(finished);
    }
}
