using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Rebase;
using Foundry.UnitTests.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Rebase.BranchRebaseCompletedHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private const int IssueNumber = 42;
    private const string NewHead = "2222222222222222222222222222222222222222";

    private static readonly DateTimeOffset EnteredAt = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RequestedAt = EnteredAt.AddSeconds(5);
    private static readonly DateTimeOffset Now = RequestedAt.AddMinutes(1);

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly CapturingIntegrationEventDispatcher _dispatcher = new();
    private readonly WebhookNudgeQueue _nudgeQueue = new(NullLogger<WebhookNudgeQueue>.Instance);
    private readonly FakeTimeProvider _timeProvider = new(Now);
    private readonly MonitoredRepository _repository;

    public HandleAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();

        _repository = MonitoredRepository.Create(
            RepositorySlug.Create("owner/repo").ValueOrThrow(),
            "github.com",
            null).ValueOrThrow();
        _dbContext.Set<MonitoredRepository>().Add(_repository);
        _dbContext.SaveChanges();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    public static TheoryData<string, string, string?> ResolvingOutcomes => new()
    {
        { BranchRebaseOutcomeJsonConverter.UpToDateToken, "up_to_date", null },
        { BranchRebaseOutcomeJsonConverter.RebasedToken, "rebased", null },
        { BranchRebaseOutcomeJsonConverter.ConflictToken, "conflict", null },
        { BranchRebaseOutcomeJsonConverter.AlreadyUpstreamToken, "skipped", RebaseSkipReasons.AlreadyUpstream },
        { BranchRebaseOutcomeJsonConverter.ForcePushProtectedToken, "skipped", RebaseSkipReasons.ForcePushProtected },
        { BranchRebaseOutcomeJsonConverter.NotFoundToken, "skipped", RebaseSkipReasons.NotFound },
        { BranchRebaseOutcomeJsonConverter.PermissionDeniedToken, "skipped", RebaseSkipReasons.PermissionDenied },
    };

    private static BranchRebaseOutcome OutcomeFor(string token) => token switch
    {
        BranchRebaseOutcomeJsonConverter.UpToDateToken => new BranchRebaseOutcome.UpToDate(),
        BranchRebaseOutcomeJsonConverter.RebasedToken => new BranchRebaseOutcome.Rebased(CommitSha.From(NewHead)),
        BranchRebaseOutcomeJsonConverter.ConflictToken => new BranchRebaseOutcome.Conflict(),
        BranchRebaseOutcomeJsonConverter.AlreadyUpstreamToken => new BranchRebaseOutcome.AlreadyUpstream(),
        BranchRebaseOutcomeJsonConverter.ForcePushProtectedToken => new BranchRebaseOutcome.ForcePushProtected(),
        BranchRebaseOutcomeJsonConverter.NotFoundToken => new BranchRebaseOutcome.NotFound(),
        BranchRebaseOutcomeJsonConverter.PermissionDeniedToken => new BranchRebaseOutcome.PermissionDenied(),
        _ => throw new ArgumentOutOfRangeException(nameof(token), token, null),
    };

    private BranchRebaseCompletedHandler BuildSut() =>
        new(
            _dbContext,
            _dispatcher,
            _nudgeQueue,
            _timeProvider,
            NullLogger<BranchRebaseCompletedHandler>.Instance);

    private BranchRebaseCompleted Completed(BranchRebaseOutcome outcome, DateTimeOffset? enteredAt = null) =>
        new(_repository.Id, IssueNumber, enteredAt ?? EnteredAt, outcome);

    private PendingRebase SeedRequestedEpisode(Action<PendingRebase>? arrange = null)
    {
        PendingRebase rebase = PendingRebase.Start(_repository.Id, IssueNumber, EnteredAt);
        rebase.RecordRequested(RequestedAt);
        arrange?.Invoke(rebase);
        _dbContext.Set<PendingRebase>().Add(rebase);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
        return rebase;
    }

    private PendingRebase LoadProgress()
    {
        _dbContext.ChangeTracker.Clear();
        return _dbContext.Set<PendingRebase>().Single();
    }

    private List<Nudge> DrainNudges()
    {
        List<Nudge> nudges = [];
        while (_nudgeQueue.Reader.TryRead(out Nudge nudge))
        {
            nudges.Add(nudge);
        }

        return nudges;
    }

    [Theory]
    [MemberData(nameof(ResolvingOutcomes))]
    public async Task WhenTheOutcomeResolves_RaisesRebaseResolvedWithTheMappedOutcome(
        string token,
        string expectedOutcome,
        string? expectedReason)
    {
        // Arrange
        SeedRequestedEpisode();

        // Act
        await BuildSut().HandleAsync(Completed(OutcomeFor(token)), TestContext.Current.CancellationToken);

        // Assert
        RebaseResolved resolved = _dispatcher.DispatchedEvents.OfType<RebaseResolved>().ShouldHaveSingleItem();
        resolved.ShouldSatisfyAllConditions(
            () => resolved.RepositoryId.ShouldBe(_repository.Id),
            () => resolved.IssueNumber.ShouldBe(IssueNumber),
            () => resolved.Outcome.ShouldBe(expectedOutcome),
            () => resolved.Reason.ShouldBe(expectedReason));
    }

    [Fact]
    public async Task WhenTheOutcomeResolves_MarksTheEpisodeResolved()
    {
        // Arrange
        SeedRequestedEpisode();

        // Act
        await BuildSut().HandleAsync(
            Completed(new BranchRebaseOutcome.Rebased(CommitSha.From(NewHead))),
            TestContext.Current.CancellationToken);

        // Assert
        LoadProgress().ResolvedAt.ShouldBe(Now);
        DrainNudges().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheEpisodeKeyDoesNotMatch_IgnoresTheOutcome()
    {
        // Arrange
        SeedRequestedEpisode();

        // Act
        await BuildSut().HandleAsync(
            Completed(new BranchRebaseOutcome.Conflict(), EnteredAt.AddHours(-1)),
            TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
        LoadProgress().IsResolved.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenTheCompletionIsACheck_LeavesThePendingEpisodeUnresolved()
    {
        // Arrange — a check completion that even names the pending episode's key.
        SeedRequestedEpisode();
        BranchRebaseCompleted check = Completed(new BranchRebaseOutcome.Conflict()) with { CheckKey = "pr-head:default-head" };

        // Act
        await BuildSut().HandleAsync(check, TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
        LoadProgress().IsResolved.ShouldBeFalse();
        DrainNudges().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheRowIsGone_IgnoresTheOutcome()
    {
        // Act
        await BuildSut().HandleAsync(Completed(new BranchRebaseOutcome.Conflict()), TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
        _dbContext.Set<PendingRebase>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheEpisodeAlreadyResolved_IgnoresTheOutcome()
    {
        // Arrange — the pull request closed while the rebase ran.
        SeedRequestedEpisode(r => r.MarkResolved(RequestedAt.AddSeconds(30)));

        // Act
        await BuildSut().HandleAsync(Completed(new BranchRebaseOutcome.Conflict()), TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
        LoadProgress().ResolvedAt.ShouldBe(RequestedAt.AddSeconds(30));
    }

    [Fact]
    public async Task WhenTheHeadIsStale_ClearsTheRequestAndNudgesTheStepToAskAgain()
    {
        // Arrange
        SeedRequestedEpisode();

        // Act
        await BuildSut().HandleAsync(Completed(new BranchRebaseOutcome.StaleHead()), TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
        PendingRebase progress = LoadProgress();
        progress.ShouldSatisfyAllConditions(
            () => progress.StaleHeadAttempts.ShouldBe(1),
            () => progress.RequestedAt.ShouldBeNull(),
            () => progress.NextAttemptAt.ShouldBeNull(),
            () => progress.TransientFailures.ShouldBe(0),
            () => progress.IsResolved.ShouldBeFalse());
        Nudge nudge = DrainNudges().ShouldHaveSingleItem();
        nudge.ShouldSatisfyAllConditions(
            () => nudge.Key.Pass.ShouldBe(NudgePass.Rebase),
            () => nudge.Key.IssueNumber.ShouldBe(IssueNumber),
            () => nudge.NotBefore.ShouldBeNull());
    }

    [Fact]
    public async Task WhenTheHeadIsStaleForTheLastAllowedTime_ResolvesSkippedStaleHead()
    {
        // Arrange
        SeedRequestedEpisode(r =>
        {
            for (int i = 1; i < RebaseStep.MaxStaleHeadAttempts; i++)
            {
                r.RecordStaleHead(RebaseStep.MaxStaleHeadAttempts);
            }
        });

        // Act
        await BuildSut().HandleAsync(Completed(new BranchRebaseOutcome.StaleHead()), TestContext.Current.CancellationToken);

        // Assert
        RebaseResolved resolved = _dispatcher.DispatchedEvents.OfType<RebaseResolved>().ShouldHaveSingleItem();
        resolved.Outcome.ShouldBe("skipped");
        resolved.Reason.ShouldBe(RebaseSkipReasons.StaleHead);
        LoadProgress().IsResolved.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTransient_SpendsOneFailureAndNudgesTheStepAfterTheBackoff()
    {
        // Arrange
        SeedRequestedEpisode();

        // Act
        await BuildSut().HandleAsync(
            Completed(new BranchRebaseOutcome.Transient("fetch timed out")),
            TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
        PendingRebase progress = LoadProgress();
        progress.ShouldSatisfyAllConditions(
            () => progress.TransientFailures.ShouldBe(1),
            () => progress.StaleHeadAttempts.ShouldBe(0),
            () => progress.RequestedAt.ShouldBeNull(),
            () => progress.NextAttemptAt.ShouldNotBeNull().ShouldBeGreaterThan(Now));
        DrainNudges().ShouldHaveSingleItem().NotBefore.ShouldBe(progress.NextAttemptAt);
    }

    [Fact]
    public async Task WhenTransientFailuresExhaustTheBudget_ResolvesSkippedProviderError()
    {
        // Arrange
        SeedRequestedEpisode(r =>
        {
            for (int i = 1; i < PendingRebase.MaxTransientFailures; i++)
            {
                r.RecordTransientFailure(RequestedAt);
            }
        });

        // Act
        await BuildSut().HandleAsync(
            Completed(new BranchRebaseOutcome.Transient("docker unavailable")),
            TestContext.Current.CancellationToken);

        // Assert
        RebaseResolved resolved = _dispatcher.DispatchedEvents.OfType<RebaseResolved>().ShouldHaveSingleItem();
        resolved.Outcome.ShouldBe("skipped");
        resolved.Reason.ShouldBe(RebaseSkipReasons.ProviderError);
        LoadProgress().IsResolved.ShouldBeTrue();
    }
}
