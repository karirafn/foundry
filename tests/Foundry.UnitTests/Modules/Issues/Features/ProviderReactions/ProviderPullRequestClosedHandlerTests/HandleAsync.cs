using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.ProviderReactions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.ProviderReactions.ProviderPullRequestClosedHandlerTests;

/// <summary>Which state fails is each state's own declaration, covered row by row in ProviderClosureByState.</summary>
public sealed class HandleAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly CapturingDomainEventDispatcher _dispatcher;
    private readonly CapturingLogger<ProviderPullRequestClosedHandler> _logger;
    private readonly ProviderPullRequestClosedHandler _sut;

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
        _logger = new CapturingLogger<ProviderPullRequestClosedHandler>();
        _sut = new ProviderPullRequestClosedHandler(_dbContext, _dispatcher, _logger);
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

    [Fact]
    public async Task WhenTheStateFails_SavesTheContinuableFailedIssueAsAPersonsTransitionAndDispatchesIssueContinuableFailed()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        Issue review = await SeedAsync(new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(7)
            .Review());

        // Act
        await _sut.HandleAsync(
            new ProviderPullRequestClosed(RepositoryId: repositoryId, IssueNumber: 7),
            TestContext.Current.CancellationToken);

        // Assert
        Issue saved = await LoadAsync(repositoryId);
        IssueStepTransition row = await TransitionLogReader.LastAsync(_dbContext, review.Id);
        saved.ShouldSatisfyAllConditions(
            () => saved.ShouldBeOfType<ContinuableFailedIssue>().ShouldSatisfyAllConditions(
                failed => failed.FailureCategory.ShouldBe(FailureCategory.PrClosed),
                failed => failed.FailureReason.ShouldBe("Pull request closed without merge")),
            () => (row.State, row.Actor, row.WorkerRunId).ShouldBe(("continuable_failed", TransitionActor.Person, (WorkerRunId?)null)),
            () => _dispatcher.DispatchedEvents.OfType<IssueContinuableFailed>().ShouldHaveSingleItem().IssueId.ShouldBe(review.Id));
    }

    [Fact]
    public async Task WhenTheStateIgnoresTheClosure_LeavesTheIssueUnchangedAndLogsAWarning()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        await SeedAsync(new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(2)
            .AwaitingInputWithoutPullRequest(branchHasCommits: true));

        // Act
        await _sut.HandleAsync(
            new ProviderPullRequestClosed(RepositoryId: repositoryId, IssueNumber: 2),
            TestContext.Current.CancellationToken);

        // Assert
        Issue saved = await LoadAsync(repositoryId);
        saved.ShouldSatisfyAllConditions(
            () => saved.ShouldBeOfType<AwaitingInputIssue>().ResumeTarget.ShouldBeOfType<ResumeTarget.Continuation>(),
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty(),
            () => _logger.Entries.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                entry => entry.Level.ShouldBe(LogLevel.Warning),
                entry => entry.Message.ShouldContain(nameof(AwaitingInputIssue))));
    }

    [Fact]
    public async Task WhenTheIssueIsNotFound_LogsAWarningAndDispatchesNothing()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();

        // Act
        await _sut.HandleAsync(
            new ProviderPullRequestClosed(RepositoryId: repositoryId, IssueNumber: 404),
            TestContext.Current.CancellationToken);

        // Assert
        _logger.ShouldSatisfyAllConditions(
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty(),
            () => _logger.Entries.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                entry => entry.Level.ShouldBe(LogLevel.Warning),
                entry => entry.Message.ShouldContain("not found")));
    }
}
