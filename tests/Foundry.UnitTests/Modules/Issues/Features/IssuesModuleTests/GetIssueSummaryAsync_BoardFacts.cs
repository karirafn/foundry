using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.IssuesModuleTests;

public sealed class GetIssueSummaryAsync_BoardFacts : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly StubWorkerRunQueries _workerRunQueries = new();
    private readonly IIssueQueries _sut;

    public GetIssueSummaryAsync_BoardFacts()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _sut = new IssueQueries(
            _dbContext,
            new NullRepositorySlugQueries(),
            new NullRepositoryEligibilityQuery(),
            _workerRunQueries,
            new InFlightWorkerCountQuery(_dbContext, new NullWorkerRunQueries()),
            new NullGlobalSettingsQueries(),
            new StubMergeQueueQueries(),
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

    private async Task<TIssue> SeedAsync<TIssue>(TIssue issue)
        where TIssue : Issue
    {
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        return issue;
    }

    private async Task<IssueSummary> SummaryOfAsync(Issue issue) =>
        (await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken)).ShouldNotBeNull();

    [Fact]
    public async Task WhenTheIssueHasASlotHoldingRun_HoldsSlot()
    {
        // Arrange
        InProgressIssue inProgress = await SeedAsync(new IssueBuilder().InProgress());
        _workerRunQueries.SetHoldsSlot(inProgress.Id.Value);

        // Act
        IssueSummary summary = await SummaryOfAsync(inProgress);

        // Assert
        summary.HoldsSlot.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTheIssueHasNoSlotHoldingRun_DoesNotHoldASlot()
    {
        // Arrange
        InProgressIssue inProgress = await SeedAsync(new IssueBuilder().InProgress());

        // Act
        IssueSummary summary = await SummaryOfAsync(inProgress);

        // Assert
        summary.HoldsSlot.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenACompletedIssuesPostmortemRunHoldsASlot_TheResolvedListMarksItHoldingASlot()
    {
        // Arrange
        CompletedIssue holding = await SeedAsync(new IssueBuilder().WithIssueNumber(1).Merged());
        CompletedIssue idle = await SeedAsync(new IssueBuilder().WithIssueNumber(2).Merged());
        _workerRunQueries.SetHoldsSlot(holding.Id.Value);

        // Act
        PagedIssues page = await _sut.GetResolvedIssueSummariesAsync(
            new ResolvedIssueFilter(null, ["completed"], null, null), cursor: null, limit: 10, TestContext.Current.CancellationToken);

        // Assert
        page.Items.Single(s => s.Id == holding.Id.Value).HoldsSlot.ShouldBeTrue();
        page.Items.Single(s => s.Id == idle.Id.Value).HoldsSlot.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenAnActiveIssueHoldsASlot_TheActiveListMarksIt()
    {
        // Arrange
        InProgressIssue holding = await SeedAsync(new IssueBuilder().WithIssueNumber(1).InProgress());
        InProgressIssue idle = await SeedAsync(new IssueBuilder().WithIssueNumber(2).InProgress());
        _workerRunQueries.SetHoldsSlot(holding.Id.Value);

        // Act
        IReadOnlyList<IssueSummary> summaries = await _sut.GetActiveIssueSummariesAsync(
            repositoryId: null, states: null, TestContext.Current.CancellationToken);

        // Assert
        summaries.Single(s => s.Id == holding.Id.Value).HoldsSlot.ShouldBeTrue();
        summaries.Single(s => s.Id == idle.Id.Value).HoldsSlot.ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhenCompleted_CarriesWhetherThePullRequestWasMerged(bool merged)
    {
        // Arrange
        IssueBuilder builder = new();
        CompletedIssue completed = await SeedAsync(merged ? builder.Merged() : builder.Completed());

        // Act
        IssueSummary summary = await SummaryOfAsync(completed);

        // Assert
        summary.PullRequestMerged.ShouldBe(merged);
    }

    [Fact]
    public async Task WhenActive_HasNoPullRequestMergedValue()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(new IssueBuilder().Review());

        // Act
        IssueSummary summary = await SummaryOfAsync(review);

        // Assert
        summary.PullRequestMerged.ShouldBeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhenInReview_CarriesWhetherFoundryMarkedThePullRequestReady(bool marked)
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().Review();
        if (marked)
        {
            review.RecordPullRequestMarkedReady(review.PullRequestUrl);
        }

        await SeedAsync(review);

        // Act
        IssueSummary summary = await SummaryOfAsync(review);

        // Assert
        summary.PullRequestMarkedReady.ShouldBe(marked);
    }

    public static TheoryData<string> BlockedStates => ["blocked", "triage_blocked", "revision_blocked", "continuation_blocked"];

    private static Issue BlockedIn(string state, IReadOnlyList<int> blockers) => state switch
    {
        "blocked" => new IssueBuilder().Blocked(blockers),
        "triage_blocked" => new IssueBuilder().TriageBlocked(blockers),
        "revision_blocked" => new IssueBuilder().RevisionBlocked(blockers),
        "continuation_blocked" => new IssueBuilder().ContinuationBlocked(blockers),
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    [Theory]
    [MemberData(nameof(BlockedStates))]
    public async Task WhenBlocked_ListsTheSameBlockersAsTheDetail(string state)
    {
        // Arrange
        Issue blocked = await SeedAsync(BlockedIn(state, [3, 5]));
        Result<IssueDetail> detail = await _sut.GetIssueDetailAsync(blocked.Id, TestContext.Current.CancellationToken);

        // Act
        IssueSummary summary = await SummaryOfAsync(blocked);

        // Assert
        summary.State.ShouldBe(state);
        summary.BlockedBy.ShouldBe([3, 5]);
        detail.ShouldBeOfType<Result<IssueDetail>.Success>().Value
            .StateDetails.ShouldNotBeNull().BlockedBy.ShouldNotBeNull()
            .Select(b => b.IssueNumber).ShouldBe(summary.BlockedBy.ShouldNotBeNull());
    }

    [Fact]
    public async Task WhenNotInABlockedStateButHoldingBlockerNumbers_ListsNoBlockers()
    {
        // Arrange
        DetectedIssue detected = await SeedAsync(new IssueBuilder().WithBlockedBy([4]).Detected());

        // Act
        IssueSummary summary = await SummaryOfAsync(detected);

        // Assert
        summary.BlockedBy.ShouldNotBeNull().ShouldBeEmpty();
    }
}
