using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Runs;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Runs.IssueRunFactQueriesTests;

public sealed class GetIssueRunFactsAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public GetIssueRunFactsAsync()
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

    private static ActiveRun Activate(StartingRun starting) =>
        starting.Activate(ContainerId.From("container-facts"), branchName: null, MonitoredRepositoryId.New());

    private async Task SaveAsync(params WorkerRun[] runs)
    {
        _dbContext.Set<WorkerRun>().AddRange(runs);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
    }

    [Fact]
    public async Task WhenTheIssueHasCompletedAndFailedRuns_ReturnsEachWithItsOutcomeAndFailureCategory()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        CompletedRun triage = Activate(StartingRun.Begin(issueId, WorkerRunId.New(), WorkerRole.Triage))
            .Complete(exitCode: 0, branchName: null, pullRequestUrl: null);
        FailedRun implement = Activate(StartingRun.Begin(issueId, WorkerRunId.New(), WorkerRole.Implement))
            .Fail(new FailureReason.NonZeroExit(1), branchNameOrNull: null, containerOutput: null, resultSummary: null);
        CompletedRun otherIssue = Activate(StartingRun.Begin(IssueId.New(), WorkerRunId.New(), WorkerRole.Triage))
            .Complete(exitCode: 0, branchName: null, pullRequestUrl: null);
        await SaveAsync(triage, implement, otherIssue);
        IssueRunFactQueries sut = new(_dbContext);

        // Act
        IReadOnlyList<IssueRunFact> facts = await sut.GetIssueRunFactsAsync(issueId.Value, TestContext.Current.CancellationToken);

        // Assert
        facts.Select(fact => (fact.WorkerRunId, fact.Role, fact.Outcome, fact.FailureCategory)).ShouldBe(
        [
            (triage.Id.Value, "triage", IssueRunFact.CompletedOutcome, (string?)null),
            (implement.Id.Value, "implement", IssueRunFact.FailedOutcome, "non_zero_exit"),
        ],
        ignoreOrder: true);
    }

    [Fact]
    public async Task WhenTheIssueHasAPostmortemRun_LeavesItOut()
    {
        // Arrange
        FinishedIssueDispatch finished = new(
            IssueId.New(),
            7,
            "Title",
            "owner/repo",
            new Uri("https://example.test/owner/repo.git"),
            MonitoredRepositoryId.New(),
            new WorkerProvider.GitHub(),
            "https://example.test/api/issues/7",
            [],
            [],
            false);
        CompletedRun postmortem = Activate(StartingRun.BeginForFinishedIssue(
                finished,
                WorkerRunId.New(),
                WorkerRole.Postmortem,
                "image:tag",
                new RunModel(demand: null, string.Empty, string.Empty),
                foundryCommit: null))
            .Complete(exitCode: 0, branchName: null, pullRequestUrl: null);
        CompletedRun review = Activate(StartingRun.Begin(finished.IssueId, WorkerRunId.New(), WorkerRole.Review))
            .Complete(exitCode: 0, branchName: null, pullRequestUrl: null);
        await SaveAsync(postmortem, review);
        IssueRunFactQueries sut = new(_dbContext);

        // Act
        IReadOnlyList<IssueRunFact> facts = await sut.GetIssueRunFactsAsync(finished.IssueId.Value, TestContext.Current.CancellationToken);

        // Assert
        facts.ShouldHaveSingleItem().WorkerRunId.ShouldBe(review.Id.Value);
    }

    [Fact]
    public async Task WhenTheRunsTranscriptExists_ReturnsOnlyItsFailedToolLines()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        FailedRun run = Activate(StartingRun.Begin(issueId, WorkerRunId.New(), WorkerRole.Implement))
            .Fail(new FailureReason.NonZeroExit(1), branchNameOrNull: null, containerOutput: null, resultSummary: null);
        _dbContext.Set<WorkerRunTranscript>().Add(WorkerRunTranscript.Capture(
            run.Id,
            "→ Read src/a.cs\n  ✗ Bash dotnet test: exit 1\n✓ Edit src/a.cs\n✗ Read missing.cs: not found",
            DateTimeOffset.UtcNow));
        await SaveAsync(run);
        IssueRunFactQueries sut = new(_dbContext);

        // Act
        IReadOnlyList<IssueRunFact> facts = await sut.GetIssueRunFactsAsync(issueId.Value, TestContext.Current.CancellationToken);

        // Assert
        facts.ShouldHaveSingleItem().FailedToolLines.ShouldBe(["✗ Bash dotnet test: exit 1", "✗ Read missing.cs: not found"]);
    }

    [Fact]
    public async Task WhenTheRunsTranscriptWasPruned_ReturnsNoFailedToolLines()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        FailedRun run = Activate(StartingRun.Begin(issueId, WorkerRunId.New(), WorkerRole.Implement))
            .Fail(new FailureReason.NonZeroExit(1), branchNameOrNull: null, containerOutput: null, resultSummary: null);
        await SaveAsync(run);
        IssueRunFactQueries sut = new(_dbContext);

        // Act
        IReadOnlyList<IssueRunFact> facts = await sut.GetIssueRunFactsAsync(issueId.Value, TestContext.Current.CancellationToken);

        // Assert
        facts.ShouldHaveSingleItem().FailedToolLines.ShouldBeNull();
    }
}
