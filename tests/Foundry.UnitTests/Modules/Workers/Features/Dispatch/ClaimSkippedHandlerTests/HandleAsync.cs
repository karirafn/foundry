using Foundry.Modules.Improvement.Contracts.Queries;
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
using Foundry.UnitTests.Fakes.Improvement;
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

    private ClaimSkippedHandler BuildHandler(
        FinishedIssueDispatch? finished = null,
        bool selfImprovementEnabled = true,
        IDispatchPauseQueries? dispatchPauseQueries = null,
        IRepositoryEligibilityQuery? eligibilityQuery = null,
        IRetrospectiveInputQueries? retrospectiveInputQueries = null)
        => BuildHandler(new StubFinishedIssueQueries(finished), selfImprovementEnabled, dispatchPauseQueries, eligibilityQuery, retrospectiveInputQueries);

    private ClaimSkippedHandler BuildHandler(
        IFinishedIssueQueries finishedIssueQueries,
        bool selfImprovementEnabled = true,
        IDispatchPauseQueries? dispatchPauseQueries = null,
        IRepositoryEligibilityQuery? eligibilityQuery = null,
        IRetrospectiveInputQueries? retrospectiveInputQueries = null)
        => new(
            _dbContext,
            finishedIssueQueries,
            new NullGlobalSettingsQueries(selfImprovementEnabled),
            dispatchPauseQueries ?? new NullDispatchPauseQueries(),
            eligibilityQuery ?? new EveryRepositoryEligibleQuery(),
            retrospectiveInputQueries ?? new NullRetrospectiveInputQueries(),
            StubWorkerRoleCatalogStore.Empty(),
            new WorkerRunStartSignal(),
            _activitySignal,
            _dispatcher,
            new FixedTimeProvider(Now),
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
    public async Task WhenARetrospectiveWaits_StartsItUnderTheReservedRunWithNoIssue()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        Guid auditId = Guid.NewGuid();
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingRetrospective>().Add(PendingRetrospective.Request(auditId, DateTimeOffset.UtcNow));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildHandler().HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        StartingRun run = await _dbContext.Set<StartingRun>().SingleAsync(TestContext.Current.CancellationToken);
        run.ShouldSatisfyAllConditions(
            () => run.Id.ShouldBe(workerRunId),
            () => run.Role.ShouldBe(WorkerRole.Retrospective),
            () => run.SubjectKind.ShouldBe(RunSubjectKind.None),
            () => run.IssueId.ShouldBeNull(),
            () => run.AuditId.ShouldBe(auditId),
            () => run.Claim.ShouldBeNull(),
            () => _dbContext.Set<PendingRetrospective>().Any().ShouldBeFalse(),
            () => _dbContext.Set<DispatchReservation>().Any().ShouldBeFalse());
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
        await BuildHandler(finished).HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);

        // Assert
        _activitySignal.Reader.TryRead(out bool _).ShouldBeTrue();
    }

    [Fact]
    public async Task WhenARetrospectiveStarts_SignalsTheAgentActivityFollower()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingRetrospective>().Add(PendingRetrospective.Request(Guid.NewGuid(), DateTimeOffset.UtcNow));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildHandler().HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);

        // Assert
        _activitySignal.Reader.TryRead(out bool _).ShouldBeTrue();
    }

    [Fact]
    public async Task WhenNoRunStarts_DoesNotSignalTheAgentActivityFollower()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildHandler().HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);

        // Assert
        _activitySignal.Reader.TryRead(out bool _).ShouldBeFalse();
    }

    [Fact]
    public async Task WhenARetrospectiveAndAPostmortemWait_StartsTheRetrospectiveAndKeepsThePostmortemWaiting()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        FinishedIssueDispatch finished = Finished();
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingPostmortem>().Add(PendingPostmortem.Request(Guid.NewGuid(), finished.IssueId, DateTimeOffset.UtcNow));
        _dbContext.Set<PendingRetrospective>().Add(PendingRetrospective.Request(Guid.NewGuid(), DateTimeOffset.UtcNow));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildHandler(finished).HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        (await _dbContext.Set<StartingRun>().SingleAsync(TestContext.Current.CancellationToken)).Role.ShouldBe(WorkerRole.Retrospective);
        _dbContext.Set<PendingPostmortem>().Count().ShouldBe(1);
    }

    [Fact]
    public async Task WhenSelfImprovementIsOff_KeepsTheRetrospectiveWaitingAndReleasesTheReservation()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingRetrospective>().Add(PendingRetrospective.Request(Guid.NewGuid(), DateTimeOffset.UtcNow));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildHandler(selfImprovementEnabled: false).HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.Set<WorkerRun>().Any().ShouldBeFalse();
        _dbContext.Set<PendingRetrospective>().Count().ShouldBe(1);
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
    public async Task WhenAPostmortemStarts_PublishesItsClaimForTheTerminalEntry()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        FinishedIssueDispatch finished = Finished();
        Guid transitionId = Guid.NewGuid();
        await SeedAsync(workerRunId, PendingPostmortem.Request(transitionId, finished.IssueId, Now.AddMinutes(-1)));

        // Act
        await BuildHandler(finished).HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem()
            .ShouldBe(new PostmortemRunClaimed(finished.IssueId.Value, transitionId, workerRunId, Now));
    }

    [Fact]
    public async Task WhenARetrospectiveStarts_PublishesItsClaimForTheAudit()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        Guid auditId = Guid.NewGuid();
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingRetrospective>().Add(PendingRetrospective.Request(auditId, Now.AddMinutes(-8)));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildHandler().HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem()
            .ShouldBe(new RetrospectiveRunClaimed(auditId, workerRunId, Now));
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
        await BuildHandler(finished: null).HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem()
            .ShouldBe(new PostmortemRequestDropped(issueId.Value, transitionId, Now));
    }

    [Fact]
    public async Task WhenThePostmortemKeepsWaiting_PublishesNothing()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        FinishedIssueDispatch finished = Finished();
        await SeedAsync(workerRunId, PendingPostmortem.Request(Guid.NewGuid(), finished.IssueId, Now.AddMinutes(-1)));

        // Act
        await BuildHandler(finished, selfImprovementEnabled: false).HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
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

    [Fact]
    public async Task WhenThePostmortemsHostIsPaused_KeepsItWaitingAndReleasesTheReservation()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        FinishedIssueDispatch finished = Finished();
        await SeedAsync(workerRunId, PendingPostmortem.Request(Guid.NewGuid(), finished.IssueId, DateTimeOffset.UtcNow));
        PausedHostsDispatchPauseQueries pauses = new(new PausedHost("github.com", DateTimeOffset.UtcNow, 1, DateTimeOffset.UtcNow.AddMinutes(1)));

        // Act
        await BuildHandler(finished, dispatchPauseQueries: pauses).HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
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
            .HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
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
        await BuildHandler(finished, dispatchPauseQueries: pauses).HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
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
            .HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.Set<WorkerRun>().Any().ShouldBeFalse();
        _dbContext.Set<PendingPostmortem>().Any().ShouldBeTrue();
        _dbContext.Set<DispatchReservation>().Any().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenTheOldestPostmortemIsHeldByAHostPause_StartsTheNextOneOnAnotherHost()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        FinishedIssueDispatch held = Finished();
        FinishedIssueDispatch free = Finished();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await SeedAsync(
            workerRunId,
            PendingPostmortem.Request(Guid.NewGuid(), held.IssueId, now.AddMinutes(-2)),
            PendingPostmortem.Request(Guid.NewGuid(), free.IssueId, now.AddMinutes(-1)));
        PausedHostsDispatchPauseQueries pauses = new(new PausedHost("paused.example", now, 1, now.AddMinutes(1)));
        EveryRepositoryEligibleQuery eligibility = new(hostByRepository: new Dictionary<Guid, string>
        {
            [held.MonitoredRepositoryId.Value] = "paused.example",
        });

        // Act
        await BuildHandler(new MapFinishedIssueQueries(held, free), dispatchPauseQueries: pauses, eligibilityQuery: eligibility)
            .HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        (await _dbContext.Set<StartingRun>().SingleAsync(TestContext.Current.CancellationToken)).IssueId.ShouldBe(free.IssueId);
        (await _dbContext.Set<PendingPostmortem>().SingleAsync(TestContext.Current.CancellationToken)).IssueId.ShouldBe(held.IssueId);
    }

    [Fact]
    public async Task WhenTheRetrospectivesSourceHostIsPaused_KeepsItWaitingAndReleasesTheReservation()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        await SeedRetrospectiveAsync(workerRunId);
        PausedHostsDispatchPauseQueries pauses = new(new PausedHost("github.com", DateTimeOffset.UtcNow, 1, DateTimeOffset.UtcNow.AddMinutes(1)));

        // Act
        await BuildHandler(dispatchPauseQueries: pauses, retrospectiveInputQueries: InputReadingSource())
            .HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.Set<WorkerRun>().Any().ShouldBeFalse();
        _dbContext.Set<PendingRetrospective>().Any().ShouldBeTrue();
        _dbContext.Set<DispatchReservation>().Any().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenAnotherHostIsPaused_StartsTheRetrospective()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        await SeedRetrospectiveAsync(workerRunId);
        PausedHostsDispatchPauseQueries pauses = new(new PausedHost("paused.example", DateTimeOffset.UtcNow, 1, DateTimeOffset.UtcNow.AddMinutes(1)));

        // Act
        await BuildHandler(dispatchPauseQueries: pauses, retrospectiveInputQueries: InputReadingSource())
            .HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        (await _dbContext.Set<StartingRun>().SingleAsync(TestContext.Current.CancellationToken)).Role.ShouldBe(WorkerRole.Retrospective);
    }

    [Fact]
    public async Task WhenTheRetrospectivesSourceRepositoryIsNoLongerEligible_StartsItInsteadOfWaiting()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        await SeedRetrospectiveAsync(workerRunId);
        PausedHostsDispatchPauseQueries pauses = new(new PausedHost("github.com", DateTimeOffset.UtcNow, 1, DateTimeOffset.UtcNow.AddMinutes(1)));

        // Act
        await BuildHandler(
                dispatchPauseQueries: pauses,
                eligibilityQuery: new NullRepositoryEligibilityQuery(),
                retrospectiveInputQueries: InputReadingSource())
            .HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        (await _dbContext.Set<StartingRun>().SingleAsync(TestContext.Current.CancellationToken)).Role.ShouldBe(WorkerRole.Retrospective);
    }

    private async Task SeedRetrospectiveAsync(WorkerRunId workerRunId)
    {
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingRetrospective>().Add(PendingRetrospective.Request(Guid.NewGuid(), DateTimeOffset.UtcNow));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
    }

    private static StubRetrospectiveInputQueries InputReadingSource() =>
        new(new RetrospectiveInput(
            Guid.NewGuid(),
            "{}",
            "{}",
            "[]",
            TrackRecordJson: null,
            new RetrospectiveSource.Repository(Guid.NewGuid())));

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

    private sealed class MapFinishedIssueQueries(params FinishedIssueDispatch[] finished) : IFinishedIssueQueries
    {
        public Task<FinishedIssueDispatch?> GetFinishedIssueAsync(IssueId issueId, CancellationToken cancellationToken) =>
            Task.FromResult(finished.FirstOrDefault(f => f.IssueId == issueId));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
