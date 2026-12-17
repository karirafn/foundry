using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Features.WorkerReactions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.WorkerReactions.WorkerRunCompletedHandlerTests;

public sealed class GateRevertedPaths : IAsyncDisposable
{
    private const string BranchName = "feat/issue-5";
    private const string PullRequestUrl = "https://github.com/owner/repo/pull/5";
    private const string Head = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly IIntegrationEventHandler<WorkerRunCompleted> _sut;

    public GateRevertedPaths()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _sut = new WorkerRunCompletedHandler(
            _dbContext,
            new CapturingDomainEventDispatcher(),
            TimeProvider.System,
            NullLogger<WorkerRunCompletedHandler>.Instance);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task AnImplementRunWhoseFilesTheGateReverted_RecordsTheirPathsOnTheIssue()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        InProgressIssue inProgress = Seed(new IssueBuilder().WithMonitoredRepositoryId(repositoryId).InProgress());
        WorkerRunCompleted @event = new(
            WorkerRunId: inProgress.WorkerRunId,
            IssueId: inProgress.Id.Value,
            BranchName: BranchName,
            PullRequestUrl: PullRequestUrl,
            MergeState: WorkerRunMergeState.Open,
            Publish: new RunPublishFacts(Head, PullRequestUrl, null, 1, RevertedPaths: ["fonts/a.woff2", "fonts/a.woff2"]));

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        (await LoadAsync(repositoryId)).ShouldBeOfType<RebasePendingIssue>()
            .GateRevertedPaths.ShouldBe(["fonts/a.woff2"]);
    }

    [Fact]
    public async Task ADivergedImplementRunWhoseFilesTheGateReverted_RecordsTheirPathsOnTheIssue()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        InProgressIssue inProgress = Seed(new IssueBuilder().WithMonitoredRepositoryId(repositoryId).InProgress());
        WorkerRunCompleted @event = new(
            WorkerRunId: inProgress.WorkerRunId,
            IssueId: inProgress.Id.Value,
            BranchName: BranchName,
            PullRequestUrl: null,
            MergeState: WorkerRunMergeState.None,
            Publish: new RunPublishFacts(Head, null, $"{BranchName}-run-1", 1, BranchDivergenceReason.BranchMoved, ["fonts/a.woff2"]));

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        (await LoadAsync(repositoryId)).ShouldBeOfType<BranchDivergedIssue>()
            .GateRevertedPaths.ShouldBe(["fonts/a.woff2"]);
    }

    [Fact]
    public async Task ARevisionRunWhoseFilesTheGateReverted_AddsTheirPathsToThoseAlreadyRecorded()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        RevisionInProgressIssue revisionInProgress = Seed(new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithBranchName(BranchName)
            .WithPullRequestUrl(PullRequestUrl)
            .WithGateRevertedPaths(["fonts/a.woff2"])
            .RebasePending()
            .ResolveConflict(DateTimeOffset.UtcNow)
            .Claim(WorkerRunId.New(), DateTimeOffset.UtcNow));
        WorkerRunCompleted @event = new(
            WorkerRunId: revisionInProgress.WorkerRunId,
            IssueId: revisionInProgress.Id.Value,
            BranchName: BranchName,
            PullRequestUrl: PullRequestUrl,
            MergeState: WorkerRunMergeState.Open,
            Publish: new RunPublishFacts(Head, PullRequestUrl, null, 2, RevertedPaths: ["fonts/a.woff2", "img/logo.png"]));

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        (await LoadAsync(repositoryId)).ShouldBeOfType<RebasePendingIssue>()
            .GateRevertedPaths.ShouldBe(["fonts/a.woff2", "img/logo.png"]);
    }

    private T Seed<T>(T issue)
        where T : Issue
    {
        _dbContext.Set<Issue>().Add(issue);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
        return issue;
    }

    private async Task<Issue?> LoadAsync(MonitoredRepositoryId repositoryId)
    {
        _dbContext.ChangeTracker.Clear();
        return await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(i => i.MonitoredRepositoryId == repositoryId, TestContext.Current.CancellationToken);
    }
}
