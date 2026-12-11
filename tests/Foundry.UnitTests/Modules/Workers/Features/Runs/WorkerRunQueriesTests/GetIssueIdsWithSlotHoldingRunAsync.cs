using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Runs;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Runs.WorkerRunQueriesTests;

public sealed class GetIssueIdsWithSlotHoldingRunAsync : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public GetIssueIdsWithSlotHoldingRunAsync()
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

    private static ActiveRun Active(IssueId issueId) =>
        StartingRun.Begin(issueId, WorkerRunId.New()).Activate(
            ContainerId.From("container-" + Guid.NewGuid()),
            BranchName.From("feat/1-run"),
            MonitoredRepositoryId.New());

    private static PublishingRun Publishing(IssueId issueId) =>
        Active(issueId).BeginPublishing(
            new RunExit(0, OomKilled: false, RunStopReason.Exited, Now),
            containerOutput: null,
            verdict: null,
            pullRequestText: null);

    private static StartingRun StartingPostmortem(IssueId issueId) =>
        StartingRun.BeginForFinishedIssue(
            new FinishedIssueDispatch(
                issueId,
                7,
                "Title",
                "owner/repo",
                new Uri("https://example.test/owner/repo.git"),
                MonitoredRepositoryId.New(),
                new WorkerProvider.GitHub(),
                "https://example.test/api/issues/7",
                [],
                [],
                false),
            WorkerRunId.New(),
            WorkerRole.Postmortem,
            "worker:1",
            new RunModel(demand: null, string.Empty, string.Empty),
            foundryCommit: null);

    private async Task SeedAsync(WorkerRun run)
    {
        _dbContext.Set<WorkerRun>().Add(run);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
    }

    private Task<IReadOnlySet<Guid>> QueryAsync(params IssueId[] issueIds) =>
        new WorkerRunQueries(_dbContext).GetIssueIdsWithSlotHoldingRunAsync(
            [.. issueIds.Select(id => id.Value)],
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task WhenNoIssueIdsAreGiven_ReturnsNone()
    {
        // Arrange
        await SeedAsync(Active(IssueId.New()));

        // Act
        IReadOnlySet<Guid> result = await QueryAsync();

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReturnsTheIssuesWhoseRunIsStartingOrActive()
    {
        // Arrange
        IssueId starting = IssueId.New();
        IssueId active = IssueId.New();
        await SeedAsync(StartingRun.Begin(starting, WorkerRunId.New()));
        await SeedAsync(Active(active));

        // Act
        IReadOnlySet<Guid> result = await QueryAsync(starting, active);

        // Assert
        result.ShouldBe([starting.Value, active.Value], ignoreOrder: true);
    }

    [Fact]
    public async Task ReturnsAFinishedIssueWhosePostmortemRunIsStarting()
    {
        // Arrange
        IssueId finished = IssueId.New();
        await SeedAsync(StartingPostmortem(finished));

        // Act
        IReadOnlySet<Guid> result = await QueryAsync(finished);

        // Assert
        result.ShouldBe([finished.Value]);
    }

    [Fact]
    public async Task OmitsAnIssueOnceItsRunsContainerStopsAndItBeginsPublishing()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await SeedAsync(Active(issueId));
        (await QueryAsync(issueId)).ShouldBe([issueId.Value]);
        WorkerRun tracked = await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
        PublishingRun publishing = ((ActiveRun)tracked).BeginPublishing(
            new RunExit(0, OomKilled: false, RunStopReason.Exited, Now),
            containerOutput: null,
            verdict: null,
            pullRequestText: null);
        await _dbContext.TransitionAsync(
            (ActiveRun)tracked, publishing, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IReadOnlySet<Guid> result = await QueryAsync(issueId);

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task OmitsIssuesWhoseRunIsUnpublishedOrFinished()
    {
        // Arrange
        IssueId publishing = IssueId.New();
        IssueId retrying = IssueId.New();
        IssueId completed = IssueId.New();
        IssueId noRun = IssueId.New();
        await SeedAsync(Publishing(publishing));
        await SeedAsync(Publishing(retrying).FailPublish("provider down", transient: true, Now));
        await SeedAsync(Active(completed).Complete(exitCode: 0, branchName: null, pullRequestUrl: null));

        // Act
        IReadOnlySet<Guid> result = await QueryAsync(publishing, retrying, completed, noRun);

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task OmitsIssuesThatWereNotAskedFor()
    {
        // Arrange
        IssueId asked = IssueId.New();
        await SeedAsync(Active(asked));
        await SeedAsync(Active(IssueId.New()));

        // Act
        IReadOnlySet<Guid> result = await QueryAsync(asked);

        // Assert
        result.ShouldBe([asked.Value]);
    }
}
