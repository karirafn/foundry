using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Runs;
using Foundry.Shared;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Runs.WorkerRunQueriesTests;

public sealed class GetWorkerRunDetailAsync_TimesAndPublishedText : IAsyncDisposable
{
    private static readonly DateTimeOffset ExitedAt = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly BranchName Branch = BranchName.From("feat/42-add-retry");
    private static readonly CommitSha Head = CommitSha.From("3333333333333333333333333333333333333333");

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public GetWorkerRunDetailAsync_TimesAndPublishedText()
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

    [Fact]
    public async Task APublishedImplementRun_ShowsWhatItPublishedAndItsTimesModelAndEffort()
    {
        // Arrange
        PublishingRun publishing = Publishing("Add retry");
        publishing.RecordPublished(
            new PublishResult.Published(Head, 2, ["Add retry policy", "Test retry policy"], [], []),
            ExitedAt.AddMinutes(1));
        CompletedRun completed = publishing.Complete(0, Branch, pullRequestUrl: null);
        await SeedAsync(completed);

        // Act
        WorkerRunDetail detail = await GetDetailAsync(completed.Id);

        // Assert
        detail.ShouldSatisfyAllConditions(
            () => detail.PublishedCommitSubjects.ShouldBe(["Add retry policy", "Test retry policy"]),
            () => detail.PullRequestSummary.ShouldBe("Add retry"),
            () => detail.Model.ShouldBe("claude-opus-5-5"),
            () => detail.Effort.ShouldBe("high"),
            () => detail.CreatedAt.ShouldBe(completed.CreatedAt),
            () => detail.StartedAt.ShouldBe(completed.StartedAt),
            () => detail.StartedAt.ShouldNotBeNull(),
            () => detail.EndedAt.ShouldBe(completed.CompletedAt));
    }

    [Fact]
    public async Task ARunStillPublishing_EndsWhenItsContainerExitedAndShowsItsSummary()
    {
        // Arrange
        PublishingRun publishing = Publishing("Add retry");
        await SeedAsync(publishing);

        // Act
        WorkerRunDetail detail = await GetDetailAsync(publishing.Id);

        // Assert
        detail.ShouldSatisfyAllConditions(
            () => detail.StartedAt.ShouldBe(publishing.StartedAt),
            () => detail.EndedAt.ShouldBe(ExitedAt),
            () => detail.PullRequestSummary.ShouldBe("Add retry"),
            () => detail.PublishedCommitSubjects.ShouldBeNull());
    }

    [Fact]
    public async Task ARunDiscardedAfterItPublished_KeepsWhatItPublished()
    {
        // Arrange
        PublishingRun publishing = Publishing("Add retry");
        publishing.RecordPublished(new PublishResult.Published(Head, 1, ["Add retry policy"], [], []), ExitedAt.AddMinutes(1));
        FailedRun failed = publishing.Fail(new FailureReason.ContainerError("provider down"), Branch);
        await SeedAsync(failed);

        // Act
        WorkerRunDetail detail = await GetDetailAsync(failed.Id);

        // Assert
        detail.ShouldSatisfyAllConditions(
            () => detail.PublishedCommitSubjects.ShouldBe(["Add retry policy"]),
            () => detail.PullRequestSummary.ShouldBe("Add retry"),
            () => detail.EndedAt.ShouldBe(failed.FailedAt));
    }

    [Fact]
    public async Task ARunThatWroteNoSummaryAndPublishedNothing_ShowsNeither()
    {
        // Arrange
        PublishingRun publishing = Publishing(summary: null);
        publishing.RecordPublished(new PublishResult.NothingToPublish(), ExitedAt.AddMinutes(1));
        CompletedRun completed = publishing.Complete(0, Branch, pullRequestUrl: null);
        await SeedAsync(completed);

        // Act
        WorkerRunDetail detail = await GetDetailAsync(completed.Id);

        // Assert
        detail.ShouldSatisfyAllConditions(
            () => detail.PublishedCommitSubjects.ShouldBeNull(),
            () => detail.PullRequestSummary.ShouldBeNull());
    }

    [Fact]
    public async Task ARunThatFinishedBeforeTerminalRunsKeptPublishedText_ShowsNeither()
    {
        // Arrange
        PublishingRun publishing = Publishing("Add retry");
        publishing.RecordPublished(new PublishResult.Published(Head, 1, ["Add retry policy"], [], []), ExitedAt.AddMinutes(1));
        CompletedRun completed = publishing.Complete(0, Branch, pullRequestUrl: null);
        await SeedAsync(completed);
        await _dbContext.Database.ExecuteSqlAsync(
            $"UPDATE worker_runs SET published_commit_subjects = NULL, pull_request_summary = NULL WHERE id = {completed.Id.Value}",
            TestContext.Current.CancellationToken);

        // Act
        WorkerRunDetail detail = await GetDetailAsync(completed.Id);

        // Assert
        detail.ShouldSatisfyAllConditions(
            () => detail.PublishedCommitSubjects.ShouldBeNull(),
            () => detail.PullRequestSummary.ShouldBeNull());
    }

    [Fact]
    public async Task ABootstrapFailure_HasNoStartAndEndsWhenItFailed()
    {
        // Arrange
        FailedRun failed = StartingRun.Begin(IssueId.New(), WorkerRunId.New())
            .Fail(new FailureReason.ContainerError("docker unreachable"));
        await SeedAsync(failed);

        // Act
        WorkerRunDetail detail = await GetDetailAsync(failed.Id);

        // Assert
        detail.ShouldSatisfyAllConditions(
            () => detail.StartedAt.ShouldBeNull(),
            () => detail.EndedAt.ShouldBe(failed.FailedAt),
            () => detail.Model.ShouldBeNull(),
            () => detail.Effort.ShouldBeNull());
    }

    [Fact]
    public async Task ARunningRun_HasAStartButNoEnd()
    {
        // Arrange
        ActiveRun active = StartingRun.Begin(IssueId.New(), WorkerRunId.New())
            .Activate(ContainerId.From("container-1"), Branch, MonitoredRepositoryId.New());
        await SeedAsync(active);

        // Act
        WorkerRunDetail detail = await GetDetailAsync(active.Id);

        // Assert
        detail.ShouldSatisfyAllConditions(
            () => detail.StartedAt.ShouldBe(active.StartedAt),
            () => detail.EndedAt.ShouldBeNull());
    }

    private static PublishingRun Publishing(string? summary) =>
        StartingRun.Begin(
                IssueId.New(),
                WorkerRunId.New(),
                WorkerRole.Implement,
                runModel: new RunModel(demand: null, "claude-opus-5-5", "high"))
            .Activate(ContainerId.From("container-1"), Branch, MonitoredRepositoryId.New())
            .BeginPublishing(
                new RunExit(0, OomKilled: false, RunStopReason.Exited, ExitedAt),
                containerOutput: "log tail",
                RunVerdict.Done([]),
                summary is null ? null : new RunPullRequestText(summary, Description: null));

    private async Task SeedAsync(WorkerRun run)
    {
        _dbContext.Set<WorkerRun>().Add(run);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
    }

    private async Task<WorkerRunDetail> GetDetailAsync(WorkerRunId id)
    {
        WorkerRunQueries sut = new(_dbContext);
        Result<WorkerRunDetail> result = await sut.GetWorkerRunDetailAsync(id.Value, TestContext.Current.CancellationToken);
        return result.ShouldBeOfType<Result<WorkerRunDetail>.Success>().Value;
    }
}
