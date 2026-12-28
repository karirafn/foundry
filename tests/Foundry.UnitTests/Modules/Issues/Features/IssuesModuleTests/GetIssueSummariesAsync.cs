using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.IssuesModuleTests;

public sealed class GetIssueSummariesAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly StubMergeQueueQueries _mergeQueue = new();
    private readonly IIssueQueries _sut;
    private readonly StubRepositorySlugQueries _slugQueries;

    public GetIssueSummariesAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _slugQueries = new StubRepositorySlugQueries();
        _sut = new IssueQueries(
            _dbContext,
            _slugQueries,
            new NullRepositoryEligibilityQuery(),
            new NullWorkerRunQueries(),
            new InFlightWorkerCountQuery(_dbContext, new NullWorkerRunQueries()),
            new NullGlobalSettingsQueries(),
            _mergeQueue,
            new NullReviewConflictQueries(),
            new NullRepositoryLifecycleSettingsQueries(),
            new StubPostmortemStatusQueries(),
            new StubPendingPostmortemQueries(),
            new StubRevertedFileRestoreQueries(),
            new NullChecksRunQueries(),
            new NullChecksRunQueries(),
            TimeProvider.System);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private async Task<DetectedIssue> CreateAndPersistDetectedIssueAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        DateTimeOffset detectedAt)
    {
        DetectedIssue issue = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithTitle($"Issue {issueNumber}")
            .WithDetectedAt(detectedAt)
            .Detected();

        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return issue;
    }

    [Fact]
    public async Task WhenNoIssuesExist_ReturnsEmptyList()
    {
        // Arrange & Act
        IReadOnlyList<IssueSummary> result = await _sut.GetIssueSummariesAsync(
            repositoryId: null,
            TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenIssuesExist_ReturnsSummaryWithSlug()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        const string slug = "owner/repo";
        _slugQueries.AddSlug(repositoryId, slug);

        DateTimeOffset detectedAt = DateTimeOffset.UtcNow;
        DetectedIssue issue = await CreateAndPersistDetectedIssueAsync(repositoryId, issueNumber: 1, detectedAt);

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetIssueSummariesAsync(
            repositoryId: null,
            TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldHaveSingleItem();
        summary.ShouldSatisfyAllConditions(
            () => summary.IssueNumber.ShouldBe(1),
            () => summary.Title.ShouldBe("Issue 1"),
            () => summary.RepositorySlug.ShouldBe(slug),
            () => summary.State.ShouldBe("detected"),
            () => summary.Id.ShouldBe(issue.Id.Value),
            () => summary.DetectedAt.ShouldBe(detectedAt, tolerance: TimeSpan.FromSeconds(1)),
            () => summary.Url.ShouldBe("https://github.com/owner/repo/issues/1"));
    }

    [Theory]
    [InlineData("github")]
    [InlineData("gitlab")]
    [InlineData(null)]
    public async Task WhenRepositoryHasProviderType_SummaryCarriesProviderType(string? providerType)
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        _slugQueries.AddSlug(repositoryId, "owner/repo", providerType);
        await CreateAndPersistDetectedIssueAsync(repositoryId, issueNumber: 1, DateTimeOffset.UtcNow);

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetIssueSummariesAsync(
            repositoryId: null,
            TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldHaveSingleItem();
        summary.ProviderType.ShouldBe(providerType);
    }

    [Fact]
    public async Task WhenFilteredByRepositoryId_ReturnsOnlyMatchingIssues()
    {
        // Arrange
        MonitoredRepositoryId targetRepo = MonitoredRepositoryId.New();
        MonitoredRepositoryId otherRepo = MonitoredRepositoryId.New();
        _slugQueries.AddSlug(targetRepo, "owner/target");
        _slugQueries.AddSlug(otherRepo, "owner/other");

        await CreateAndPersistDetectedIssueAsync(targetRepo, issueNumber: 1, DateTimeOffset.UtcNow);
        await CreateAndPersistDetectedIssueAsync(otherRepo, issueNumber: 2, DateTimeOffset.UtcNow);

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetIssueSummariesAsync(
            repositoryId: targetRepo,
            TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldHaveSingleItem();
        summary.IssueNumber.ShouldBe(1);
    }

    [Fact]
    public async Task WhenMultipleIssuesExist_SortedByDetectedAtDescending()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        _slugQueries.AddSlug(repositoryId, "owner/repo");

        DateTimeOffset earlier = DateTimeOffset.UtcNow.AddHours(-2);
        DateTimeOffset later = DateTimeOffset.UtcNow.AddHours(-1);

        await CreateAndPersistDetectedIssueAsync(repositoryId, issueNumber: 1, detectedAt: earlier);
        await CreateAndPersistDetectedIssueAsync(repositoryId, issueNumber: 2, detectedAt: later);

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetIssueSummariesAsync(
            repositoryId: null,
            TestContext.Current.CancellationToken);

        // Assert
        result.Count.ShouldBe(2);
        result[0].IssueNumber.ShouldBe(2);
        result[1].IssueNumber.ShouldBe(1);
    }

    [Fact]
    public async Task WhenDetectedIssueExists_FailureClassificationIsNull()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        _slugQueries.AddSlug(repositoryId, "owner/repo");
        await CreateAndPersistDetectedIssueAsync(repositoryId, issueNumber: 1, DateTimeOffset.UtcNow);

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetIssueSummariesAsync(
            repositoryId: null,
            TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldHaveSingleItem();
        summary.FailureClassification.ShouldBeNull();
    }

    [Fact]
    public async Task WhenUsageLimitedFailedIssueExists_FailureClassificationIsUsageLimited()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        _slugQueries.AddSlug(repositoryId, "owner/repo");

        DetectedIssue detected = await CreateAndPersistDetectedIssueAsync(repositoryId, issueNumber: 1, DateTimeOffset.UtcNow);
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        InProgressIssue inProgress = queued.Claim(WorkerRunId.New(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        FailedIssue failed = inProgress.MarkFailed("Usage limit reached", DateTimeOffset.UtcNow, FailureCategory.UsageLimited);
        await _dbContext.TransitionAsync(inProgress, failed, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetIssueSummariesAsync(
            repositoryId: null,
            TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldHaveSingleItem();
        summary.FailureClassification.ShouldBe(FailureCategory.UsageLimitedToken);
    }

    [Fact]
    public async Task WhenUsageLimitedContinuableFailedIssueExists_FailureClassificationIsUsageLimited()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        _slugQueries.AddSlug(repositoryId, "owner/repo");

        DetectedIssue detected = await CreateAndPersistDetectedIssueAsync(repositoryId, issueNumber: 1, DateTimeOffset.UtcNow);
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        WorkerRunId workerRunId = WorkerRunId.New();
        InProgressIssue inProgress = queued.Claim(workerRunId, DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        ContinuableFailedIssue continuableFailed = inProgress.MarkContinuableFailed(
            branchName: "feat/issue-1",
            failureReason: "Usage limit reached",
            failureCategory: FailureCategory.UsageLimited,
            failedAt: DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(inProgress, continuableFailed, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetIssueSummariesAsync(
            repositoryId: null,
            TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldHaveSingleItem();
        summary.FailureClassification.ShouldBe(FailureCategory.UsageLimitedToken);
    }

    [Fact]
    public async Task WhenFailedIssueExists_FailureClassificationEqualsStoredCategory()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        _slugQueries.AddSlug(repositoryId, "owner/repo");

        DetectedIssue detected = await CreateAndPersistDetectedIssueAsync(repositoryId, issueNumber: 1, DateTimeOffset.UtcNow);
        FreshQueuedIssue queued = detected.Enqueue();
        await _dbContext.TransitionAsync(detected, queued, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        InProgressIssue inProgress = queued.Claim(WorkerRunId.New(), DateTimeOffset.UtcNow);
        await _dbContext.TransitionAsync(queued, inProgress, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);
        FailedIssue failed = inProgress.MarkFailed("Non-zero exit code: 1", DateTimeOffset.UtcNow, FailureCategory.NonZeroExit);
        await _dbContext.TransitionAsync(inProgress, failed, new NullDomainEventDispatcher(), TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetIssueSummariesAsync(
            repositoryId: null,
            TestContext.Current.CancellationToken);

        // Assert
        IssueSummary summary = result.ShouldHaveSingleItem();
        summary.FailureClassification.ShouldBe(FailureCategory.NonZeroExitToken);
    }

    private MergePendingIssue SeedMergePendingIssue(MonitoredRepositoryId repositoryId, int issueNumber)
    {
        MergePendingIssue issue = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .MergePending();
        _dbContext.Set<Issue>().Add(issue);
        _dbContext.SaveChanges();
        return issue;
    }

    [Fact]
    public async Task WhenAMergePendingIssueWaitsToCatchUp_ItsMergeStepIsWaiting()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedMergePendingIssue(repositoryId, 41);
        SeedMergePendingIssue(repositoryId, 42);
        _mergeQueue.Waiting.Add((repositoryId, 42));

        // Act
        IReadOnlyList<IssueSummary> result = await _sut.GetIssueSummariesAsync(
            repositoryId: null,
            TestContext.Current.CancellationToken);

        // Assert
        result.OrderBy(s => s.IssueNumber)
            .Select(s => (s.IssueNumber, s.Lifecycle.ShouldNotBeNull().Single(l => l.Status == LifecycleStepInfo.CurrentStatus).Phase))
            .ShouldBe([(41, "running"), (42, "waiting")]);
    }

    [Fact]
    public async Task WhenIssuesAreMergePending_ReadsWaitingEntriesOnceForTheirRepositories()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        MonitoredRepositoryId otherRepositoryId = MonitoredRepositoryId.New();
        SeedMergePendingIssue(repositoryId, 41);
        SeedMergePendingIssue(repositoryId, 42);
        await CreateAndPersistDetectedIssueAsync(otherRepositoryId, 43, DateTimeOffset.UtcNow);

        // Act
        await _sut.GetIssueSummariesAsync(repositoryId: null, TestContext.Current.CancellationToken);

        // Assert
        _mergeQueue.WaitingReads.ShouldHaveSingleItem().ShouldBe([repositoryId]);
    }

    [Fact]
    public async Task WhenNoIssueIsMergePending_ReadsNoWaitingEntries()
    {
        // Arrange
        await CreateAndPersistDetectedIssueAsync(MonitoredRepositoryId.New(), 41, DateTimeOffset.UtcNow);

        // Act
        await _sut.GetIssueSummariesAsync(repositoryId: null, TestContext.Current.CancellationToken);

        // Assert
        _mergeQueue.WaitingReads.ShouldBeEmpty();
    }
}
