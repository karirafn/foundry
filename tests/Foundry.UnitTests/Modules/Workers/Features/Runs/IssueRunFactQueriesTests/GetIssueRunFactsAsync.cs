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

    private static RecordedReviewVerdict Verdict(
        ReviewVerdictOutcome outcome,
        IReadOnlyList<ReviewFinding>? findings = null,
        IReadOnlyList<ReviewCriterionAnswer>? criteria = null,
        ReviewTests? tests = null,
        IReadOnlyList<ReviewScanFindingAnswer>? scanFindings = null) =>
        new(
            "Summary",
            findings ?? [],
            [],
            criteria ?? [],
            tests ?? new ReviewTests(ReviewTestsAssessment.Adequate, "Covered.", []),
            outcome,
            "abc123",
            "patch",
            ScanFindings: scanFindings);

    private static ReviewFinding Finding(ReviewSeverity severity, string path) =>
        new(path, 3, severity, ReviewCategory.Correctness, null, $"Problem in {path}");

    private async Task<IssueRunFact> ReviewFactAsync(RecordedReviewVerdict? verdict)
    {
        IssueId issueId = IssueId.New();
        CompletedRun review = Activate(StartingRun.Begin(issueId, WorkerRunId.New(), WorkerRole.Review))
            .Complete(exitCode: 0, branchName: null, pullRequestUrl: null, reviewVerdict: verdict);
        await SaveAsync(review);
        IssueRunFactQueries sut = new(_dbContext);

        IReadOnlyList<IssueRunFact> facts = await sut.GetIssueRunFactsAsync(issueId.Value, TestContext.Current.CancellationToken);

        return facts.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task WhenAReviewRequestedChanges_ReturnsOnlyWhatRequestedThemInOrder()
    {
        // Arrange
        RecordedReviewVerdict verdict = Verdict(
            ReviewVerdictOutcome.ChangesRequested,
            findings:
            [
                Finding(ReviewSeverity.Blocking, "src/a.cs"),
                Finding(ReviewSeverity.Advisory, "src/b.cs"),
                Finding(ReviewSeverity.Blocking, "src/c.cs"),
            ],
            criteria:
            [
                new ReviewCriterionAnswer("AC1", ReviewCriterionStatus.Met, "Done."),
                new ReviewCriterionAnswer("AC2", ReviewCriterionStatus.Unmet, "Not sent."),
                new ReviewCriterionAnswer("AC3", ReviewCriterionStatus.NotVerifiable, "Unknown."),
            ],
            tests: new ReviewTests(ReviewTestsAssessment.Missing, "No error test.", []),
            scanFindings:
            [
                new ReviewScanFindingAnswer("SF1", ScanFindingDisposition.Advisory, "Maybe."),
                new ReviewScanFindingAnswer("SF2", ScanFindingDisposition.Blocking, "Reached."),
                new ReviewScanFindingAnswer("SF3", ScanFindingDisposition.NotExploitable, "Unused."),
            ]);

        // Act
        IssueRunFact fact = await ReviewFactAsync(verdict);

        // Assert
        fact.ReviewReasons.ShouldBe(
        [
            new ReviewReason.Finding(ReviewCategory.Correctness, "src/a.cs", "Problem in src/a.cs"),
            new ReviewReason.Finding(ReviewCategory.Correctness, "src/c.cs", "Problem in src/c.cs"),
            new ReviewReason.UnmetCriterion("AC2", "Not sent."),
            new ReviewReason.MissingTests("No error test."),
            new ReviewReason.ScanFinding("SF2", "Reached."),
        ]);
    }

    [Theory]
    [InlineData(ReviewVerdictOutcome.Approved)]
    [InlineData(ReviewVerdictOutcome.ApprovedForPerson)]
    public async Task WhenAReviewApprovedWithAdvisoryFindings_ReturnsNoReviewReasons(ReviewVerdictOutcome outcome)
    {
        // Act
        IssueRunFact fact = await ReviewFactAsync(Verdict(outcome, findings: [Finding(ReviewSeverity.Advisory, "src/a.cs")]));

        // Assert
        fact.ReviewReasons.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenAReviewRunRecordedNoVerdict_ReturnsNoReviewReasons()
    {
        // Act
        IssueRunFact fact = await ReviewFactAsync(verdict: null);

        // Assert
        fact.ReviewReasons.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenAReviewCarriedAnApproval_ReturnsNoReviewReasons()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        RecordedReviewVerdict carried = Verdict(ReviewVerdictOutcome.Approved, findings: [Finding(ReviewSeverity.Advisory, "src/a.cs")])
            .CarryTo("def456", WorkerRunId.New());
        StartingRun starting = StartingRun.Begin(issueId, WorkerRunId.New(), WorkerRole.Review);
        starting.RecordSuppliedReviewFacts(new SuppliedReviewFacts(
            PullRequestUrl.From("https://github.com/owner/repo/pull/7"),
            CommitSha.From("0123456789abcdef0123456789abcdef01234567"),
            PatchId.From("abcdef0123456789abcdef0123456789abcdef01"),
            [ClassifiedPath.Of(new ChangedPath(ChangeStatus.Modified, "src/a.cs"))],
            []));
        CompletedRun review = starting.CompleteCarried(carried);
        await SaveAsync(review);
        IssueRunFactQueries sut = new(_dbContext);

        // Act
        IReadOnlyList<IssueRunFact> facts = await sut.GetIssueRunFactsAsync(issueId.Value, TestContext.Current.CancellationToken);

        // Assert
        facts.ShouldHaveSingleItem().ReviewReasons.ShouldBeEmpty();
    }
}
