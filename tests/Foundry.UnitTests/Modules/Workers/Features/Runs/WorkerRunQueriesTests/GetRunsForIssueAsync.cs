using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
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

public sealed class GetRunsForIssueAsync : IAsyncDisposable
{
    private static readonly DateTimeOffset Base = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly BranchName Branch = BranchName.From("feat/42-add-retry");

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public GetRunsForIssueAsync()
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
    public async Task AnIssueWithNoRuns_ReturnsAnEmptyList()
    {
        // Arrange
        await SeedAsync(StartingRun.Begin(IssueId.New(), WorkerRunId.New()), Base);

        // Act
        IReadOnlyList<IssueRunSummary> runs = await GetRunsAsync(IssueId.New());

        // Assert
        runs.ShouldBeEmpty();
    }

    [Fact]
    public async Task RunsOfEveryRole_AreReturnedOldestFirst()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        StartingRun postmortem = StartingRun.Begin(issueId, WorkerRunId.New(), WorkerRole.Postmortem);
        StartingRun review = StartingRun.Begin(issueId, WorkerRunId.New(), WorkerRole.Review);
        StartingRun triage = StartingRun.Begin(issueId, WorkerRunId.New(), WorkerRole.Triage);
        StartingRun implement = StartingRun.Begin(issueId, WorkerRunId.New(), WorkerRole.Implement);
        await SeedAsync(postmortem, Base.AddHours(4));
        await SeedAsync(review, Base.AddHours(2));
        await SeedAsync(triage, Base);
        await SeedAsync(implement, Base.AddHours(1));

        // Act
        IReadOnlyList<IssueRunSummary> runs = await GetRunsAsync(issueId);

        // Assert
        runs.Select(run => run.WorkerRunId).ShouldBe([triage.Id, implement.Id, review.Id, postmortem.Id]);
        runs.Select(run => run.Role).ShouldBe(["triage", "implement", "review", "postmortem"]);
    }

    [Fact]
    public async Task RunsCreatedAtTheSameInstant_AreOrderedByRunId()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        StartingRun later = StartingRun.Begin(issueId, new WorkerRunId(Guid.Parse("ffffffff-0000-0000-0000-000000000000")));
        StartingRun earlier = StartingRun.Begin(issueId, new WorkerRunId(Guid.Parse("00000000-0000-0000-0000-000000000001")));
        await SeedAsync(later, Base);
        await SeedAsync(earlier, Base);

        // Act
        IReadOnlyList<IssueRunSummary> runs = await GetRunsAsync(issueId);

        // Assert
        runs.Select(run => run.WorkerRunId).ShouldBe([earlier.Id, later.Id]);
    }

    [Fact]
    public async Task ARunThatNeverStarted_HasNoStartOrEnd()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        StartingRun starting = StartingRun.Begin(issueId, WorkerRunId.New());
        await SeedAsync(starting, Base);

        // Act
        IssueRunSummary run = (await GetRunsAsync(issueId)).ShouldHaveSingleItem();

        // Assert
        run.ShouldSatisfyAllConditions(
            () => run.State.ShouldBe("starting"),
            () => run.CreatedAt.ShouldBe(Base),
            () => run.StartedAt.ShouldBeNull(),
            () => run.EndedAt.ShouldBeNull(),
            () => run.HasStoredLog.ShouldBeFalse());
    }

    [Fact]
    public async Task ABootstrapFailure_HasNoStartButEndsWhenItFailed()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        FailedRun failed = StartingRun.Begin(issueId, WorkerRunId.New())
            .Fail(new FailureReason.ContainerError("docker unreachable"));
        await SeedAsync(failed, Base);

        // Act
        IssueRunSummary run = (await GetRunsAsync(issueId)).ShouldHaveSingleItem();

        // Assert
        run.ShouldSatisfyAllConditions(
            () => run.State.ShouldBe("failed"),
            () => run.StartedAt.ShouldBeNull(),
            () => run.EndedAt.ShouldBe(failed.FailedAt),
            () => run.FailureCategory.ShouldBe(failed.Reason.CategoryToken));
    }

    [Fact]
    public async Task ARunningRun_HasAStartButNoEnd()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        ActiveRun active = StartingRun.Begin(issueId, WorkerRunId.New())
            .Activate(ContainerId.From("container-1"), Branch, MonitoredRepositoryId.New());
        await SeedAsync(active, Base);

        // Act
        IssueRunSummary run = (await GetRunsAsync(issueId)).ShouldHaveSingleItem();

        // Assert
        run.ShouldSatisfyAllConditions(
            () => run.State.ShouldBe("running"),
            () => run.StartedAt.ShouldBe(active.StartedAt),
            () => run.EndedAt.ShouldBeNull());
    }

    [Fact]
    public async Task APublishingRun_EndsWhenItsContainerExited()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        DateTimeOffset exitedAt = Base.AddMinutes(30);
        PublishingRun publishing = StartingRun.Begin(issueId, WorkerRunId.New())
            .Activate(ContainerId.From("container-1"), Branch, MonitoredRepositoryId.New())
            .BeginPublishing(new RunExit(0, OomKilled: false, RunStopReason.Exited, exitedAt), "log tail", RunVerdict.Done([]), pullRequestText: null);
        await SeedAsync(publishing, Base);

        // Act
        IssueRunSummary run = (await GetRunsAsync(issueId)).ShouldHaveSingleItem();

        // Assert
        run.ShouldSatisfyAllConditions(
            () => run.State.ShouldBe("publishing"),
            () => run.StartedAt.ShouldBe(publishing.StartedAt),
            () => run.EndedAt.ShouldBe(exitedAt),
            () => run.HasStoredLog.ShouldBeTrue());
    }

    [Fact]
    public async Task ACompletedRun_CarriesItsTelemetryModelAndEffort()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        RunResultSummary result = RunResultSummary.Create(
            "done", "success", isError: false, durationMs: 120_000, numTurns: 12, totalCostUsd: 1.25m,
            new TokenUsage(100, 200, 300, 40));
        CompletedRun completed = StartingRun.Begin(
                issueId,
                WorkerRunId.New(),
                WorkerRole.Triage,
                runModel: new RunModel(demand: null, "claude-opus-5-5", "high"))
            .Activate(ContainerId.From("container-1"), branchName: null, MonitoredRepositoryId.New())
            .Complete(0, branchName: null, pullRequestUrl: null, result);
        await SeedAsync(completed, Base);

        // Act
        IssueRunSummary run = (await GetRunsAsync(issueId)).ShouldHaveSingleItem();

        // Assert
        run.ShouldSatisfyAllConditions(
            () => run.State.ShouldBe("completed"),
            () => run.EndedAt.ShouldBe(completed.CompletedAt),
            () => run.DurationMs.ShouldBe(120_000),
            () => run.TotalCostUsd.ShouldBe(1.25m),
            () => run.InputTokens.ShouldBe(600),
            () => run.OutputTokens.ShouldBe(40),
            () => run.Model.ShouldBe("claude-opus-5-5"),
            () => run.Effort.ShouldBe("high"),
            () => run.FailureCategory.ShouldBeNull());
    }

    [Fact]
    public async Task ARunDispatchedWithNoModelOrEffort_ShowsNeither()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        StartingRun starting = StartingRun.Begin(
            issueId,
            WorkerRunId.New(),
            WorkerRole.Review,
            runModel: new RunModel(demand: null, string.Empty, string.Empty));
        await SeedAsync(starting, Base);

        // Act
        IssueRunSummary run = (await GetRunsAsync(issueId)).ShouldHaveSingleItem();

        // Assert
        run.ShouldSatisfyAllConditions(
            () => run.Model.ShouldBeNull(),
            () => run.Effort.ShouldBeNull());
    }

    [Fact]
    public async Task AFinishedRunWithAStoredTranscript_HasAStoredLog()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        CompletedRun completed = CompletedWithOutput(issueId, containerOutput: null);
        await SeedAsync(completed, Base);
        _dbContext.Set<WorkerRunTranscript>().Add(WorkerRunTranscript.Capture(completed.Id, "transcript", Base));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        IssueRunSummary run = (await GetRunsAsync(issueId)).ShouldHaveSingleItem();

        // Assert
        run.HasStoredLog.ShouldBeTrue();
    }

    [Fact]
    public async Task AFinishedRunWithAPrunedTranscriptAndNoContainerOutput_HasNoStoredLog()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await SeedAsync(CompletedWithOutput(issueId, containerOutput: null), Base);

        // Act
        IssueRunSummary run = (await GetRunsAsync(issueId)).ShouldHaveSingleItem();

        // Assert
        run.HasStoredLog.ShouldBeFalse();
    }

    [Fact]
    public async Task AFinishedRunWithAPrunedTranscriptButKeptContainerOutput_HasAStoredLog()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await SeedAsync(CompletedWithOutput(issueId, containerOutput: "log tail"), Base);

        // Act
        IssueRunSummary run = (await GetRunsAsync(issueId)).ShouldHaveSingleItem();

        // Assert
        run.HasStoredLog.ShouldBeTrue();
    }

    [Fact]
    public async Task ACarriedOverReview_NamesTheRunItWasCarriedFrom()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        WorkerRunId sourceRunId = WorkerRunId.New();
        StartingRun starting = StartingRun.Begin(issueId, WorkerRunId.New(), WorkerRole.Review);
        starting.RecordSuppliedReviewFacts(new SuppliedReviewFacts(
            PullRequestUrl.From("https://github.com/acme/app/pull/7"),
            CommitSha.From("fedcba9876543210fedcba9876543210fedcba98"),
            patchId: null,
            classifiedPaths: [],
            criteria: [],
            addedLines: []));
        RecordedReviewVerdict carried = new(
            "Summary.",
            [],
            [],
            [],
            new ReviewTests(ReviewTestsAssessment.Adequate, "Covered.", []),
            ReviewVerdictOutcome.Approved,
            "fedcba9876543210fedcba9876543210fedcba98",
            "patch-id",
            CarriedFrom: new ReviewCarry(sourceRunId, "0123456789abcdef0123456789abcdef01234567"));
        await SeedAsync(starting.CompleteCarried(carried), Base);

        // Act
        IssueRunSummary run = (await GetRunsAsync(issueId)).ShouldHaveSingleItem();

        // Assert
        run.CarriedFromRunId.ShouldBe(sourceRunId);
    }

    [Fact]
    public async Task ARunThatWasNotCarried_NamesNoSourceRun()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await SeedAsync(CompletedWithOutput(issueId, containerOutput: null), Base);

        // Act
        IssueRunSummary run = (await GetRunsAsync(issueId)).ShouldHaveSingleItem();

        // Assert
        run.CarriedFromRunId.ShouldBeNull();
    }

    private static CompletedRun CompletedWithOutput(IssueId issueId, string? containerOutput) =>
        StartingRun.Begin(issueId, WorkerRunId.New())
            .Activate(ContainerId.From("container-1"), Branch, MonitoredRepositoryId.New())
            .Complete(0, Branch, pullRequestUrl: null, containerOutput: containerOutput);

    // A run's creation time comes from the clock, so it is back-dated in its column after the run is stored.
    private async Task SeedAsync(WorkerRun run, DateTimeOffset createdAt)
    {
        _dbContext.Set<WorkerRun>().Add(run);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        await _dbContext.Database.ExecuteSqlAsync(
            $"UPDATE worker_runs SET created_at = {createdAt:O} WHERE id = {run.Id.Value}",
            TestContext.Current.CancellationToken);
    }

    private async Task<IReadOnlyList<IssueRunSummary>> GetRunsAsync(IssueId issueId)
    {
        WorkerRunQueries sut = new(_dbContext);
        return await sut.GetRunsForIssueAsync(issueId.Value, TestContext.Current.CancellationToken);
    }
}
