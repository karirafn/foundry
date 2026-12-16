using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts;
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
        bool selfImprovementEnabled = true,
        IDispatchPauseQueries? dispatchPauseQueries = null,
        IRepositoryEligibilityQuery? eligibilityQuery = null,
        IRetrospectiveInputQueries? retrospectiveInputQueries = null,
        IVettingInputQueries? vettingInputQueries = null,
        FoundryRepositorySetting? foundryRepository = null)
        => new(
            _dbContext,
            new NullGlobalSettingsQueries(selfImprovementEnabled, foundryRepository: foundryRepository),
            dispatchPauseQueries ?? new NullDispatchPauseQueries(),
            eligibilityQuery ?? new EveryRepositoryEligibleQuery(),
            retrospectiveInputQueries ?? new NullRetrospectiveInputQueries(),
            vettingInputQueries ?? new StubVettingInputQueries(),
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
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingPostmortem>().Add(PendingPostmortem.Request(Guid.NewGuid(), IssueId.From(Guid.NewGuid()), DateTimeOffset.UtcNow));
        _dbContext.Set<PendingRetrospective>().Add(PendingRetrospective.Request(Guid.NewGuid(), DateTimeOffset.UtcNow));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildHandler().HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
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

    [Fact]
    public async Task WhenOnlyAPostmortemWaits_KeepsItWaitingAndReleasesTheReservation()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        await SeedAsync(workerRunId, PendingPostmortem.Request(Guid.NewGuid(), IssueId.From(Guid.NewGuid()), Now.AddMinutes(-1)));

        // Act
        await BuildHandler().HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.ShouldSatisfyAllConditions(
            () => _dbContext.Set<WorkerRun>().Any().ShouldBeFalse(),
            () => _dbContext.Set<PendingPostmortem>().Any().ShouldBeTrue(),
            () => _dbContext.Set<DispatchReservation>().Any().ShouldBeFalse());
    }

    [Fact]
    public async Task WhenAVettingAndARetrospectiveWait_StartsTheVettingAndKeepsTheRetrospectiveWaiting()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        PendingVetting vetting = PendingVetting.Request(Guid.NewGuid(), 1, Guid.NewGuid(), Now.AddMinutes(-1));
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingRetrospective>().Add(PendingRetrospective.Request(Guid.NewGuid(), Now.AddMinutes(-9)));
        _dbContext.Set<PendingVetting>().Add(vetting);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildHandler().HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        StartingRun run = await _dbContext.Set<StartingRun>().SingleAsync(TestContext.Current.CancellationToken);
        PendingVetting served = await _dbContext.Set<PendingVetting>().SingleAsync(TestContext.Current.CancellationToken);
        run.ShouldSatisfyAllConditions(
            () => run.Id.ShouldBe(workerRunId),
            () => run.Role.ShouldBe(WorkerRole.Vetting),
            () => run.Role.ClaimsIssue.ShouldBeFalse(),
            () => run.IssueId.ShouldBeNull(),
            () => run.AuditId.ShouldBeNull(),
            () => run.SuggestionId.ShouldBe(vetting.SuggestionId),
            () => run.VettingId.ShouldBe(vetting.VettingId),
            () => served.WorkerRunId.ShouldBe(workerRunId),
            () => _dbContext.Set<PendingRetrospective>().Count().ShouldBe(1),
            () => _dbContext.Set<DispatchReservation>().Any().ShouldBeFalse());
    }

    [Fact]
    public async Task WhenTwoVettingsWait_StartsTheOldestRequest()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        PendingVetting newer = PendingVetting.Request(Guid.NewGuid(), 0, Guid.NewGuid(), Now.AddMinutes(-1));
        PendingVetting older = PendingVetting.Request(Guid.NewGuid(), 0, Guid.NewGuid(), Now.AddMinutes(-5));
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingVetting>().AddRange(newer, older);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildHandler().HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        (await _dbContext.Set<StartingRun>().SingleAsync(TestContext.Current.CancellationToken)).VettingId.ShouldBe(older.VettingId);
    }

    [Fact]
    public async Task WhenTheOnlyVettingIsAlreadyRunning_StartsTheRetrospective()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        PendingVetting running = PendingVetting.Request(Guid.NewGuid(), 0, Guid.NewGuid(), Now.AddMinutes(-5));
        running.Start(WorkerRunId.New());
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingVetting>().Add(running);
        _dbContext.Set<PendingRetrospective>().Add(PendingRetrospective.Request(Guid.NewGuid(), Now.AddMinutes(-1)));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await BuildHandler().HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        (await _dbContext.Set<StartingRun>().SingleAsync(TestContext.Current.CancellationToken)).Role.ShouldBe(WorkerRole.Retrospective);
    }

    [Fact]
    public async Task WhenSelfImprovementIsOff_KeepsTheVettingWaitingAndReleasesTheReservation()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        await SeedVettingAsync(workerRunId);

        // Act
        await BuildHandler(selfImprovementEnabled: false).HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.Set<WorkerRun>().Any().ShouldBeFalse();
        (await _dbContext.Set<PendingVetting>().SingleAsync(TestContext.Current.CancellationToken)).WorkerRunId.ShouldBeNull();
        _dbContext.Set<DispatchReservation>().Any().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenTheVettingsTargetHostIsPaused_KeepsItWaitingAndStartsTheRetrospective()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        Guid targetRepositoryId = Guid.NewGuid();
        await SeedVettingAsync(workerRunId);
        _dbContext.Set<PendingRetrospective>().Add(PendingRetrospective.Request(Guid.NewGuid(), Now.AddMinutes(-1)));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        PausedHostsDispatchPauseQueries pauses = new(new PausedHost("gitlab.example", Now, 1, Now.AddMinutes(1)));
        EveryRepositoryEligibleQuery eligibility = new(hostByRepository: new Dictionary<Guid, string> { [targetRepositoryId] = "gitlab.example" });

        // Act
        await BuildHandler(
                dispatchPauseQueries: pauses,
                eligibilityQuery: eligibility,
                vettingInputQueries: VettingInputTargeting(targetRepositoryId))
            .HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        (await _dbContext.Set<StartingRun>().SingleAsync(TestContext.Current.CancellationToken)).Role.ShouldBe(WorkerRole.Retrospective);
        (await _dbContext.Set<PendingVetting>().SingleAsync(TestContext.Current.CancellationToken)).WorkerRunId.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTheFoundryRepositorysHostIsPaused_KeepsTheVettingWaitingAndReleasesTheReservation()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        await SeedVettingAsync(workerRunId);
        PausedHostsDispatchPauseQueries pauses = new(new PausedHost("github.com", Now, 1, Now.AddMinutes(1)));

        // Act
        await BuildHandler(
                dispatchPauseQueries: pauses,
                vettingInputQueries: VettingInputTargeting(targetRepositoryId: null),
                foundryRepository: new FoundryRepositorySetting.Monitored(Guid.NewGuid()))
            .HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        _dbContext.Set<WorkerRun>().Any().ShouldBeFalse();
        (await _dbContext.Set<PendingVetting>().SingleAsync(TestContext.Current.CancellationToken)).WorkerRunId.ShouldBeNull();
        _dbContext.Set<DispatchReservation>().Any().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenAnotherHostIsPaused_StartsTheVetting()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        await SeedVettingAsync(workerRunId);
        PausedHostsDispatchPauseQueries pauses = new(new PausedHost("paused.example", Now, 1, Now.AddMinutes(1)));

        // Act
        await BuildHandler(
                dispatchPauseQueries: pauses,
                vettingInputQueries: VettingInputTargeting(Guid.NewGuid()),
                foundryRepository: new FoundryRepositorySetting.Monitored(Guid.NewGuid()))
            .HandleAsync(new ClaimSkipped(workerRunId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        (await _dbContext.Set<StartingRun>().SingleAsync(TestContext.Current.CancellationToken)).Role.ShouldBe(WorkerRole.Vetting);
    }

    private async Task SeedVettingAsync(WorkerRunId workerRunId)
    {
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingVetting>().Add(PendingVetting.Request(Guid.NewGuid(), 0, Guid.NewGuid(), Now.AddMinutes(-3)));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
    }

    private static StubVettingInputQueries VettingInputTargeting(Guid? targetRepositoryId) =>
        new(new VettingInput(Guid.Empty, Guid.Empty, 0, targetRepositoryId, "{}", "[]"));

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
            FrictionJson: null,
            new RetrospectiveSource.Repository(Guid.NewGuid())));

    private async Task SeedAsync(WorkerRunId workerRunId, params PendingPostmortem[] pending)
    {
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingPostmortem>().AddRange(pending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
