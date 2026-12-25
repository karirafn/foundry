using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Issues.Features.StateChanges;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.StateChanges.PostmortemStatusChangedHandlerTests;

/// <summary>A post-mortem status change re-broadcasts the finished issue, so an open pane and the board update.</summary>
public sealed class HandleAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly StubPostmortemStatusQueries _postmortems = new();
    private readonly CapturingIssueBroadcaster _broadcaster = new();
    private readonly PostmortemStatusChangedHandler _sut;

    public HandleAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        IssueQueries issueQueries = new(
            _dbContext,
            new NullRepositorySlugQueries(),
            new NullRepositoryEligibilityQuery(),
            new NullWorkerRunQueries(),
            new InFlightWorkerCountQuery(_dbContext, new NullWorkerRunQueries()),
            new NullGlobalSettingsQueries(),
            new NullMergeQueueQueries(),
            new NullReviewConflictQueries(),
            new NullRepositoryLifecycleSettingsQueries(),
            _postmortems,
            new StubPendingPostmortemQueries(),
            new StubRevertedFileRestoreQueries(),
            new NullChecksRunQueries(),
            new NullChecksRunQueries(),
            TimeProvider.System);
        _sut = new PostmortemStatusChangedHandler(new IssueStateChangedHandler(issueQueries, _broadcaster));
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WhenTheIssueExists_BroadcastsItsSummaryWithThePostmortemStep()
    {
        // Arrange
        CompletedIssue issue = new IssueBuilder().Completed();
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        _postmortems.Records[issue.Id.Value] = new PostmortemStatusInfo(
            PostmortemStatusTokens.Running,
            SkippedReason: null,
            FailureCategory: null,
            issue.EnteredStateAt);

        // Act
        await _sut.HandleAsync(
            new PostmortemStatusChanged(issue.Id.Value, PostmortemStatusTokens.Running, issue.EnteredStateAt),
            TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = _broadcaster.Summaries.ShouldHaveSingleItem();
        summary.Lifecycle.ShouldNotBeNull().Single(l => l.Step == LifecycleStepInfo.PostmortemStep)
            .ShouldBe(new LifecycleStepInfo("postmortem", "claude", "current", "running"));
    }

    [Fact]
    public async Task WhenThePostmortemCompletes_BroadcastsTheSummaryAsNoLongerAwaitingIt()
    {
        // Arrange
        CompletedIssue issue = new IssueBuilder().Completed();
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        _postmortems.Records[issue.Id.Value] = new PostmortemStatusInfo(
            PostmortemStatusTokens.Completed,
            SkippedReason: null,
            FailureCategory: null,
            issue.EnteredStateAt);

        // Act
        await _sut.HandleAsync(
            new PostmortemStatusChanged(issue.Id.Value, PostmortemStatusTokens.Completed, issue.EnteredStateAt),
            TestContext.Current.CancellationToken);

        // Assert
        _broadcaster.Summaries.ShouldHaveSingleItem().AwaitsPostmortem.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenThePostmortemIsRequested_BroadcastsTheSummaryAsAwaitingIt()
    {
        // Arrange
        CompletedIssue issue = new IssueBuilder().Completed();
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        _postmortems.Records[issue.Id.Value] = new PostmortemStatusInfo(
            PostmortemStatusTokens.Requested,
            SkippedReason: null,
            FailureCategory: null,
            issue.EnteredStateAt);

        // Act
        await _sut.HandleAsync(
            new PostmortemStatusChanged(issue.Id.Value, PostmortemStatusTokens.Requested, issue.EnteredStateAt),
            TestContext.Current.CancellationToken);

        // Assert
        _broadcaster.Summaries.ShouldHaveSingleItem().AwaitsPostmortem.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTheIssueNoLongerExists_BroadcastsNothing()
    {
        // Act
        await _sut.HandleAsync(
            new PostmortemStatusChanged(Guid.NewGuid(), PostmortemStatusTokens.Skipped, DateTimeOffset.UtcNow),
            TestContext.Current.CancellationToken);

        // Assert
        _broadcaster.Summaries.ShouldBeEmpty();
    }

    private sealed class CapturingIssueBroadcaster : IIssueBroadcaster
    {
        public List<IssueSummary> Summaries { get; } = [];

        public Task BroadcastAsync(IssueSummary summary, CancellationToken cancellationToken)
        {
            Summaries.Add(summary);
            return Task.CompletedTask;
        }
    }
}
