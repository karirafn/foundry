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

namespace Foundry.UnitTests.Modules.Issues.Features.ProviderReactions.ProviderIssueClosedHandlerTests;

/// <summary>Which state completes is each state's own declaration, covered row by row in ProviderClosureByState.</summary>
public sealed class HandleAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly CapturingDomainEventDispatcher _dispatcher;
    private readonly CapturingLogger<ProviderIssueClosedHandler> _logger;
    private readonly ProviderIssueClosedHandler _sut;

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
        _logger = new CapturingLogger<ProviderIssueClosedHandler>();
        _sut = new ProviderIssueClosedHandler(_dbContext, _dispatcher, _logger);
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
    public async Task WhenTheStateCompletes_SavesTheCompletedIssueAsAPersonsTransitionAndDispatchesIssueCompleted()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        Issue review = await SeedAsync(new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(7)
            .Review());

        // Act
        await _sut.HandleAsync(
            new ProviderIssueClosed(RepositoryId: repositoryId, IssueNumber: 7, PullRequestMerged: true),
            TestContext.Current.CancellationToken);

        // Assert
        Issue saved = await LoadAsync(repositoryId);
        IssueStepTransition row = await TransitionLogReader.LastAsync(_dbContext, review.Id);
        saved.ShouldSatisfyAllConditions(
            () => saved.ShouldBeOfType<CompletedIssue>().PullRequestMerged.ShouldBeTrue(),
            () => (row.State, row.Actor, row.WorkerRunId).ShouldBe(("completed", TransitionActor.Person, (WorkerRunId?)null)),
            () => _dispatcher.DispatchedEvents.OfType<IssueCompleted>().ShouldHaveSingleItem().IssueId.ShouldBe(review.Id));
    }

    [Fact]
    public async Task WhenTheStateDoesNotComplete_LeavesTheIssueUnchangedAndLogsAWarning()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        await SeedAsync(new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(2)
            .FreshQueued());

        // Act
        await _sut.HandleAsync(
            new ProviderIssueClosed(RepositoryId: repositoryId, IssueNumber: 2, PullRequestMerged: false),
            TestContext.Current.CancellationToken);

        // Assert
        Issue saved = await LoadAsync(repositoryId);
        saved.ShouldSatisfyAllConditions(
            () => saved.ShouldBeOfType<FreshQueuedIssue>(),
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty(),
            () => _logger.Entries.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                entry => entry.Level.ShouldBe(LogLevel.Warning),
                entry => entry.Message.ShouldContain(nameof(FreshQueuedIssue))));
    }

    [Fact]
    public async Task WhenTheIssueIsNotFound_LogsAWarningAndDispatchesNothing()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();

        // Act
        await _sut.HandleAsync(
            new ProviderIssueClosed(RepositoryId: repositoryId, IssueNumber: 404, PullRequestMerged: false),
            TestContext.Current.CancellationToken);

        // Assert
        _logger.ShouldSatisfyAllConditions(
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty(),
            () => _logger.Entries.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                entry => entry.Level.ShouldBe(LogLevel.Warning),
                entry => entry.Message.ShouldContain("not found")));
    }
}
