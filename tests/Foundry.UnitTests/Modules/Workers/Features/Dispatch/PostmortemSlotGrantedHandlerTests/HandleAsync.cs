using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Activity;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.PostmortemSlotGrantedHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly AgentActivityReconcileSignal _activitySignal = new();
    private readonly CapturingIntegrationEventDispatcher _dispatcher = new();
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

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

    private PostmortemSlotGrantedHandler BuildHandler(
        FinishedIssueDispatch? finished = null,
        IDispatchPauseQueries? dispatchPauseQueries = null,
        IRepositoryEligibilityQuery? eligibilityQuery = null)
        => new(
            _dbContext,
            new StubFinishedIssueQueries(finished),
            new NullGlobalSettingsQueries(true),
            dispatchPauseQueries ?? new NullDispatchPauseQueries(),
            eligibilityQuery ?? new EveryRepositoryEligibleQuery(),
            StubWorkerRoleCatalogStore.Empty(),
            new WorkerRunStartSignal(),
            _activitySignal,
            _dispatcher,
            new FixedTimeProvider(Now),
            NullLogger<PostmortemSlotGrantedHandler>.Instance);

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
        await BuildHandler(finished).HandleAsync(new PostmortemSlotGranted(workerRunId, finished.IssueId.Value), TestContext.Current.CancellationToken);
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
    public async Task WhenAPostmortemStarts_SignalsTheAgentActivityFollower()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        FinishedIssueDispatch finished = Finished();
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingPostmortem>().Add(PendingPostmortem.Request(Guid.NewGuid(), finished.IssueId, DateTimeOffset.UtcNow));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildHandler(finished).HandleAsync(new PostmortemSlotGranted(workerRunId, finished.IssueId.Value), TestContext.Current.CancellationToken);

        // Assert
        _activitySignal.Reader.TryRead(out bool _).ShouldBeTrue();
    }

    [Fact]
    public async Task WhenThePostmortemsIssueIsGone_DropsItAndReleasesTheReservation()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueId issueId = IssueId.From(Guid.NewGuid());
        await SeedAsync(workerRunId, PendingPostmortem.Request(Guid.NewGuid(), issueId, DateTimeOffset.UtcNow));

        // Act
        await BuildHandler(finished: null).HandleAsync(new PostmortemSlotGranted(workerRunId, issueId.Value), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.Set<WorkerRun>().Any().ShouldBeFalse();
        _dbContext.Set<PendingPostmortem>().Any().ShouldBeFalse();
        _dbContext.Set<DispatchReservation>().Any().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenAPostmortemStarts_PublishesItsClaimForTheTerminalEntry()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        FinishedIssueDispatch finished = Finished();
        Guid transitionId = Guid.NewGuid();
        await SeedAsync(workerRunId, PendingPostmortem.Request(transitionId, finished.IssueId, Now.AddMinutes(-1)));

        // Act
        await BuildHandler(finished).HandleAsync(new PostmortemSlotGranted(workerRunId, finished.IssueId.Value), TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem()
            .ShouldBe(new PostmortemRunClaimed(finished.IssueId.Value, transitionId, workerRunId, Now));
    }

    [Fact]
    public async Task WhenThePostmortemsIssueIsGone_PublishesThatItsRequestWasDropped()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueId issueId = IssueId.From(Guid.NewGuid());
        Guid transitionId = Guid.NewGuid();
        await SeedAsync(workerRunId, PendingPostmortem.Request(transitionId, issueId, Now.AddMinutes(-1)));

        // Act
        await BuildHandler(finished: null).HandleAsync(new PostmortemSlotGranted(workerRunId, issueId.Value), TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem()
            .ShouldBe(new PostmortemRequestDropped(issueId.Value, transitionId, Now));
    }

    [Fact]
    public async Task WhenThePostmortemsHostIsPaused_KeepsItWaitingAndReleasesTheReservation()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        FinishedIssueDispatch finished = Finished();
        await SeedAsync(workerRunId, PendingPostmortem.Request(Guid.NewGuid(), finished.IssueId, DateTimeOffset.UtcNow));
        PausedHostsDispatchPauseQueries pauses = new(new PausedHost("github.com", DateTimeOffset.UtcNow, 1, DateTimeOffset.UtcNow.AddMinutes(1)));

        // Act
        await BuildHandler(finished, dispatchPauseQueries: pauses).HandleAsync(new PostmortemSlotGranted(workerRunId, finished.IssueId.Value), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.Set<WorkerRun>().Any().ShouldBeFalse();
        _dbContext.Set<PendingPostmortem>().Any().ShouldBeTrue();
        _dbContext.Set<DispatchReservation>().Any().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenThePackageProxyIsPausedAndTheRepositoryDeclaresPackageSources_KeepsThePostmortemWaiting()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        FinishedIssueDispatch finished = Finished();
        await SeedAsync(workerRunId, PendingPostmortem.Request(Guid.NewGuid(), finished.IssueId, DateTimeOffset.UtcNow));
        PausedHostsDispatchPauseQueries pauses = new()
        {
            PackageProxyPause = new PausedPackageProxy(DateTimeOffset.UtcNow, 1, DateTimeOffset.UtcNow.AddMinutes(1)),
        };

        // Act
        await BuildHandler(finished, dispatchPauseQueries: pauses, eligibilityQuery: new EveryRepositoryEligibleQuery(declaresPackageSources: true))
            .HandleAsync(new PostmortemSlotGranted(workerRunId, finished.IssueId.Value), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.Set<WorkerRun>().Any().ShouldBeFalse();
        _dbContext.Set<PendingPostmortem>().Any().ShouldBeTrue();
    }

    [Fact]
    public async Task WhenThePackageProxyIsPausedAndTheRepositoryDeclaresNoPackageSources_StartsThePostmortem()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        FinishedIssueDispatch finished = Finished();
        await SeedAsync(workerRunId, PendingPostmortem.Request(Guid.NewGuid(), finished.IssueId, DateTimeOffset.UtcNow));
        PausedHostsDispatchPauseQueries pauses = new()
        {
            PackageProxyPause = new PausedPackageProxy(DateTimeOffset.UtcNow, 1, DateTimeOffset.UtcNow.AddMinutes(1)),
        };

        // Act
        await BuildHandler(finished, dispatchPauseQueries: pauses).HandleAsync(new PostmortemSlotGranted(workerRunId, finished.IssueId.Value), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        (await _dbContext.Set<StartingRun>().SingleAsync(TestContext.Current.CancellationToken)).Id.ShouldBe(workerRunId);
    }

    [Fact]
    public async Task WhenThePostmortemsRepositoryIsNotEligible_KeepsItWaiting()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        FinishedIssueDispatch finished = Finished();
        await SeedAsync(workerRunId, PendingPostmortem.Request(Guid.NewGuid(), finished.IssueId, DateTimeOffset.UtcNow));

        // Act
        await BuildHandler(finished, eligibilityQuery: new NullRepositoryEligibilityQuery())
            .HandleAsync(new PostmortemSlotGranted(workerRunId, finished.IssueId.Value), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.Set<WorkerRun>().Any().ShouldBeFalse();
        _dbContext.Set<PendingPostmortem>().Any().ShouldBeTrue();
        _dbContext.Set<DispatchReservation>().Any().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenNoReservationExists_StartsNothingAndKeepsThePostmortemWaiting()
    {
        // Arrange — the sweep already released the reservation, or the grant is a redelivery
        FinishedIssueDispatch finished = Finished();
        _dbContext.Set<PendingPostmortem>().Add(PendingPostmortem.Request(Guid.NewGuid(), finished.IssueId, Now.AddMinutes(-1)));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildHandler(finished).HandleAsync(new PostmortemSlotGranted(WorkerRunId.New(), finished.IssueId.Value), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.ShouldSatisfyAllConditions(
            () => _dbContext.Set<WorkerRun>().Any().ShouldBeFalse(),
            () => _dbContext.Set<PendingPostmortem>().Any().ShouldBeTrue());
    }

    [Fact]
    public async Task WhenNoPostmortemWaitsForTheIssue_StartsNothingAndReleasesTheReservation()
    {
        // Arrange — the post-mortem already started under an earlier grant
        WorkerRunId workerRunId = WorkerRunId.New();
        FinishedIssueDispatch finished = Finished();
        await SeedAsync(workerRunId);

        // Act
        await BuildHandler(finished).HandleAsync(new PostmortemSlotGranted(workerRunId, finished.IssueId.Value), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.ShouldSatisfyAllConditions(
            () => _dbContext.Set<WorkerRun>().Any().ShouldBeFalse(),
            () => _dbContext.Set<DispatchReservation>().Any().ShouldBeFalse(),
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenAnotherIssuesPostmortemWaits_StartsOnlyTheGrantedOne()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        FinishedIssueDispatch granted = Finished();
        IssueId otherIssueId = IssueId.From(Guid.NewGuid());
        await SeedAsync(
            workerRunId,
            PendingPostmortem.Request(Guid.NewGuid(), otherIssueId, Now.AddHours(-2)),
            PendingPostmortem.Request(Guid.NewGuid(), granted.IssueId, Now.AddMinutes(-1)));

        // Act
        await BuildHandler(granted).HandleAsync(new PostmortemSlotGranted(workerRunId, granted.IssueId.Value), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.ShouldSatisfyAllConditions(
            () => _dbContext.Set<StartingRun>().Single().IssueId.ShouldBe(granted.IssueId),
            () => _dbContext.Set<PendingPostmortem>().Single().IssueId.ShouldBe(otherIssueId));
    }

    private async Task SeedAsync(WorkerRunId workerRunId, params PendingPostmortem[] pending)
    {
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingPostmortem>().AddRange(pending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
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

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
