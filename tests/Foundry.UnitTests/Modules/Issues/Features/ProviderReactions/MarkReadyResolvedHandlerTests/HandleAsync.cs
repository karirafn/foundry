using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Features.ProviderReactions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.ProviderReactions.MarkReadyResolvedHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private const string PullRequestUrl = "https://github.com/owner/repo/pull/10";

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly CapturingDomainEventDispatcher _dispatcher;
    private readonly IIntegrationEventHandler<MarkReadyResolved> _sut;
    private readonly MonitoredRepositoryId _repositoryId = MonitoredRepositoryId.New();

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
        _sut = new MarkReadyResolvedHandler(_dbContext, _dispatcher, TimeProvider.System, NullLogger<MarkReadyResolvedHandler>.Instance);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private IssueBuilder Builder() =>
        new IssueBuilder()
            .WithMonitoredRepositoryId(_repositoryId)
            .WithIssueNumber(1)
            .WithBranchName("feat/1-test-issue")
            .WithPullRequestUrl(PullRequestUrl);

    private void Seed(Issue issue)
    {
        _dbContext.Set<Issue>().Add(issue);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
    }

    private async Task<Issue> LoadAsync()
    {
        _dbContext.ChangeTracker.Clear();
        return await _dbContext.Set<Issue>().SingleAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhenMarked_MovesTheIssueToReviewWithThePullRequestMarkedReady()
    {
        // Arrange
        Seed(Builder().MarkReadyPending());

        // Act
        await _sut.HandleAsync(new MarkReadyResolved(_repositoryId, 1, Marked: true), TestContext.Current.CancellationToken);

        // Assert
        ReviewIssue review = (await LoadAsync()).ShouldBeOfType<ReviewIssue>();
        review.ShouldSatisfyAllConditions(
            () => review.IsPullRequestMarkedReady.ShouldBeTrue(),
            () => review.PullRequestUrl.ShouldBe(PullRequestUrl),
            () => _dispatcher.DispatchedEvents.OfType<IssueInReview>().ShouldHaveSingleItem());
    }

    [Fact]
    public async Task WhenNotMarked_MovesTheIssueToReviewWithThePullRequestUnmarked()
    {
        // Arrange
        Seed(Builder().MarkReadyPending());

        // Act
        await _sut.HandleAsync(new MarkReadyResolved(_repositoryId, 1, Marked: false), TestContext.Current.CancellationToken);

        // Assert
        ReviewIssue review = (await LoadAsync()).ShouldBeOfType<ReviewIssue>();
        review.ShouldSatisfyAllConditions(
            () => review.IsPullRequestMarkedReady.ShouldBeFalse(),
            () => _dispatcher.DispatchedEvents.OfType<IssueInReview>().ShouldHaveSingleItem());
    }

    [Fact]
    public async Task WhenDeliveredAgainAfterTheIssueLeftTheState_LeavesItAsItIs()
    {
        // Arrange
        Seed(Builder().MarkReadyPending());
        await _sut.HandleAsync(new MarkReadyResolved(_repositoryId, 1, Marked: false), TestContext.Current.CancellationToken);
        Issue afterFirst = await LoadAsync();
        int eventsAfterFirst = _dispatcher.DispatchedEvents.Count;

        // Act
        await _sut.HandleAsync(new MarkReadyResolved(_repositoryId, 1, Marked: true), TestContext.Current.CancellationToken);

        // Assert
        ReviewIssue review = (await LoadAsync()).ShouldBeOfType<ReviewIssue>();
        review.ShouldSatisfyAllConditions(
            () => review.EnteredStateAt.ShouldBe(afterFirst.EnteredStateAt),
            () => review.IsPullRequestMarkedReady.ShouldBeFalse(),
            () => _dispatcher.DispatchedEvents.Count.ShouldBe(eventsAfterFirst));
    }

    [Fact]
    public async Task WhenNoSuchIssue_DoesNothing()
    {
        // Act
        await _sut.HandleAsync(new MarkReadyResolved(_repositoryId, 99, Marked: true), TestContext.Current.CancellationToken);

        // Assert
        (await _dbContext.Set<Issue>().CountAsync(TestContext.Current.CancellationToken)).ShouldBe(0);
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
    }
}
