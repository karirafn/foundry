using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.ProviderReactions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Testing;
using Foundry.WebApi.Persistence;
using Foundry.UnitTests.Modules.Monitoring.Features.Providers.Feedback;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.ProviderReactions.ReviewPullRequestConflictedHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private const string VerifiedHead = "0123456789abcdef0123456789abcdef01234567";

    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly CapturingDomainEventDispatcher _dispatcher;
    private readonly CapturingLogger<ReviewPullRequestConflictedHandler> _logger;
    private readonly ReviewPullRequestConflictedHandler _sut;

    public HandleAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _dispatcher = new CapturingDomainEventDispatcher();
        _logger = new CapturingLogger<ReviewPullRequestConflictedHandler>();
        _sut = new ReviewPullRequestConflictedHandler(_dbContext, _dispatcher, new FakeTimeProvider(Now), _logger);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private async Task<Issue> SeedAsync(Issue issue)
    {
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        return issue;
    }

    private async Task<Issue> LoadAsync(MonitoredRepositoryId repositoryId)
    {
        _dbContext.ChangeTracker.Clear();
        return await _dbContext.Set<Issue>()
            .SingleAsync(i => i.MonitoredRepositoryId == repositoryId, TestContext.Current.CancellationToken);
    }

    private static IssueBuilder ReviewBuilder(MonitoredRepositoryId repositoryId) =>
        new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(7)
            .WithVerifiedHeadSha(VerifiedHead);

    [Fact]
    public async Task WhenTheReviewIssueIsOnTheCheckedHead_QueuesARebaseConflictRevisionCountingTheAttempt()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        Issue review = await SeedAsync(ReviewBuilder(repositoryId).Review());

        // Act
        await _sut.HandleAsync(
            new ReviewPullRequestConflicted(repositoryId, 7, VerifiedHead),
            TestContext.Current.CancellationToken);

        // Assert
        RevisionQueuedIssue queued = (await LoadAsync(repositoryId)).ShouldBeOfType<RevisionQueuedIssue>();
        queued.ShouldSatisfyAllConditions(
            q => q.Id.ShouldBe(review.Id),
            q => q.Trigger.ShouldBeOfType<RevisionTrigger.RebaseConflict>(),
            q => q.RebaseConflictAttempts.ShouldBe(1),
            q => q.EnteredStateAt.ShouldBe(Now));
    }

    [Fact]
    public async Task WhenTheRevisionIsQueued_RecordsASystemTransitionCausedByTheRebaseConflict()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        Issue review = await SeedAsync(ReviewBuilder(repositoryId).Review());

        // Act
        await _sut.HandleAsync(
            new ReviewPullRequestConflicted(repositoryId, 7, VerifiedHead),
            TestContext.Current.CancellationToken);

        // Assert
        IssueStepTransition row = await TransitionLogReader.LastAsync(_dbContext, review.Id);
        (row.State, row.Cause, row.Actor, row.WorkerRunId)
            .ShouldBe(("revision_queued", "rebase_conflict", TransitionActor.System, (WorkerRunId?)null));
    }

    [Fact]
    public async Task WhenTheRevisionIsQueued_DispatchesIssueRevisionQueued()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        Issue review = await SeedAsync(ReviewBuilder(repositoryId).Review());

        // Act
        await _sut.HandleAsync(
            new ReviewPullRequestConflicted(repositoryId, 7, VerifiedHead),
            TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.OfType<IssueRevisionQueued>().ShouldHaveSingleItem().IssueId.ShouldBe(review.Id);
    }

    [Fact]
    public async Task WhenThePullRequestMovedSinceTheCheck_LeavesTheIssueInReviewAndLogsIt()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        await SeedAsync(ReviewBuilder(repositoryId).Review());

        // Act
        await _sut.HandleAsync(
            new ReviewPullRequestConflicted(repositoryId, 7, "fedcba9876543210fedcba9876543210fedcba98"),
            TestContext.Current.CancellationToken);

        // Assert
        Issue saved = await LoadAsync(repositoryId);
        saved.ShouldSatisfyAllConditions(
            () => saved.ShouldBeOfType<ReviewIssue>(),
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty(),
            () => _logger.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Information));
    }

    [Fact]
    public async Task WhenTheConflictAttemptsReachedTheCap_LeavesTheIssueInReviewAndLogsIt()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        await SeedAsync(ReviewBuilder(repositoryId)
            .RebasePendingAfterConflicts(RebasePendingIssue.MaxRebaseConflictAttempts)
            .MarkChecksPending(new RebaseOutcome.Conflict(), Now)
            .ToReviewMarkedReady(new ChecksOutcome.Passed(), VerifiedHead, Now));

        // Act
        await _sut.HandleAsync(
            new ReviewPullRequestConflicted(repositoryId, 7, VerifiedHead),
            TestContext.Current.CancellationToken);

        // Assert
        Issue saved = await LoadAsync(repositoryId);
        saved.ShouldSatisfyAllConditions(
            () => saved.ShouldBeOfType<ReviewIssue>().RebaseConflictAttempts.ShouldBe(RebasePendingIssue.MaxRebaseConflictAttempts),
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty(),
            () => _logger.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Information));
    }

    [Fact]
    public async Task WhenTheIssueIsNotInReview_LeavesItUnchangedAndLogsIt()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        await SeedAsync(ReviewBuilder(repositoryId).RevisionQueued());

        // Act
        await _sut.HandleAsync(
            new ReviewPullRequestConflicted(repositoryId, 7, VerifiedHead),
            TestContext.Current.CancellationToken);

        // Assert
        Issue saved = await LoadAsync(repositoryId);
        saved.ShouldSatisfyAllConditions(
            () => saved.ShouldBeOfType<RevisionQueuedIssue>(),
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty(),
            () => _logger.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Information));
    }

    [Fact]
    public async Task WhenTheEventIsDeliveredAgain_IgnoresTheSecondDelivery()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        await SeedAsync(ReviewBuilder(repositoryId).Review());
        ReviewPullRequestConflicted conflicted = new(repositoryId, 7, VerifiedHead);
        await _sut.HandleAsync(conflicted, TestContext.Current.CancellationToken);

        // Act
        await _sut.HandleAsync(conflicted, TestContext.Current.CancellationToken);

        // Assert
        Issue saved = await LoadAsync(repositoryId);
        saved.ShouldSatisfyAllConditions(
            () => saved.ShouldBeOfType<RevisionQueuedIssue>().RebaseConflictAttempts.ShouldBe(1),
            () => _dispatcher.DispatchedEvents.OfType<IssueRevisionQueued>().ShouldHaveSingleItem());
    }

    [Fact]
    public async Task WhenTheIssueIsNotFound_LogsItWithoutThrowing()
    {
        // Act
        await _sut.HandleAsync(
            new ReviewPullRequestConflicted(MonitoredRepositoryId.New(), 999, VerifiedHead),
            TestContext.Current.CancellationToken);

        // Assert
        _logger.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Information);
    }
}
