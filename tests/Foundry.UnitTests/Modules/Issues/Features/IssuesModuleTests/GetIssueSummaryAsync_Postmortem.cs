using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.IssuesModuleTests;

/// <summary>
/// The summary's Post-mortem steps and post-mortem fields come from the Improvement module's record of the issue's
/// current terminal entry, read once for the whole list, and from the Self-improvement setting while none exists.
/// </summary>
public sealed class GetIssueSummaryAsync_Postmortem : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly StubPostmortemStatusQueries _postmortems = new();

    public GetIssueSummaryAsync_Postmortem()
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

    private IIssueQueries CreateSut(bool selfImprovementEnabled = true) =>
        new IssueQueries(
            _dbContext,
            new NullRepositorySlugQueries(),
            new NullRepositoryEligibilityQuery(),
            new NullWorkerRunQueries(),
            new InFlightWorkerCountQuery(_dbContext, new NullWorkerRunQueries()),
            new NullGlobalSettingsQueries(selfImprovementEnabled),
            new NullMergeQueueQueries(),
            new NullReviewConflictQueries(),
            new NullRepositoryLifecycleSettingsQueries(),
            _postmortems,
            new StubPendingPostmortemQueries(),
            new StubRevertedFileRestoreQueries(),
            new NullChecksRunQueries(),
            new NullChecksRunQueries(),
            TimeProvider.System);

    private async Task PersistAsync(params Issue[] issues)
    {
        _dbContext.Set<Issue>().AddRange(issues);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static LifecycleStepInfo PostmortemStep(IssueSummary? summary) =>
        summary.ShouldNotBeNull().Lifecycle.ShouldNotBeNull().Single(s => s.Step == LifecycleStepInfo.PostmortemStep);

    [Fact]
    public async Task WhenTheFinishedIssuesPostmortemWasSkipped_CarriesTheReasonAndSkipsTheStep()
    {
        // Arrange
        CompletedIssue completed = new IssueBuilder().Completed();
        await PersistAsync(completed);
        _postmortems.Records[completed.Id.Value] = new PostmortemStatusInfo(
            PostmortemStatusTokens.Skipped,
            PostmortemSkippedReasonTokens.NoFriction,
            FailureCategory: null,
            completed.EnteredStateAt);

        // Act
        IssueSummary? summary = await CreateSut().GetIssueSummaryAsync(completed.Id, TestContext.Current.CancellationToken);

        // Assert
        (summary.ShouldNotBeNull().PostmortemSkippedReason, PostmortemStep(summary).Status)
            .ShouldBe(("no_friction", "skipped"));
    }

    [Fact]
    public async Task WhenTheFinishedIssuesPostmortemFailed_CarriesTheCategoryAndTheStepIsCurrentFailed()
    {
        // Arrange
        CompletedIssue completed = new IssueBuilder().Completed();
        await PersistAsync(completed);
        _postmortems.Records[completed.Id.Value] = new PostmortemStatusInfo(
            PostmortemStatusTokens.Failed,
            SkippedReason: null,
            FailureCategory: "timeout",
            completed.EnteredStateAt);

        // Act
        IssueSummary? summary = await CreateSut().GetIssueSummaryAsync(completed.Id, TestContext.Current.CancellationToken);

        // Assert
        (summary.ShouldNotBeNull().PostmortemFailureCategory, PostmortemStep(summary))
            .ShouldBe(("timeout", new LifecycleStepInfo("postmortem", "claude", "current", "failed")));
    }

    [Fact]
    public async Task WhenTheRecordIsForAnEarlierTerminalEntry_CarriesNoReasonAndTheStepFollowsTheSetting()
    {
        // Arrange
        CompletedIssue completed = new IssueBuilder().Completed();
        await PersistAsync(completed);
        _postmortems.Records[completed.Id.Value] = new PostmortemStatusInfo(
            PostmortemStatusTokens.Skipped,
            PostmortemSkippedReasonTokens.NoFriction,
            FailureCategory: null,
            completed.EnteredStateAt.AddMinutes(-5));

        // Act
        IssueSummary? summary = await CreateSut(selfImprovementEnabled: false)
            .GetIssueSummaryAsync(completed.Id, TestContext.Current.CancellationToken);

        // Assert
        (summary.ShouldNotBeNull().PostmortemSkippedReason, PostmortemStep(summary).Status).ShouldBe((null, "off"));
    }

    [Fact]
    public async Task WhenTheFinishedIssuesPostmortemIsRequested_AwaitsIt()
    {
        // Arrange
        CompletedIssue completed = new IssueBuilder().Completed();
        await PersistAsync(completed);
        _postmortems.Records[completed.Id.Value] = new PostmortemStatusInfo(
            PostmortemStatusTokens.Requested,
            SkippedReason: null,
            FailureCategory: null,
            completed.EnteredStateAt);

        // Act
        IssueSummary? summary = await CreateSut().GetIssueSummaryAsync(completed.Id, TestContext.Current.CancellationToken);

        // Assert
        summary.ShouldNotBeNull().AwaitsPostmortem.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTheIssueIsActive_DoesNotAwaitAPostmortem()
    {
        // Arrange
        InProgressIssue issue = new IssueBuilder().InProgress();
        await PersistAsync(issue);

        // Act
        IssueSummary? summary = await CreateSut().GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken);

        // Assert
        summary.ShouldNotBeNull().AwaitsPostmortem.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenTheActiveListIsSummarised_ReadsThePostmortemStatusesOnceForEveryIssueInTheBatch()
    {
        // Arrange
        InProgressIssue first = new IssueBuilder().WithIssueNumber(1).InProgress();
        ChecksPendingIssue second = new IssueBuilder().WithIssueNumber(2).ChecksPending();
        await PersistAsync(first, second);

        // Act
        await CreateSut().GetActiveIssueSummariesAsync(null, null, TestContext.Current.CancellationToken);

        // Assert
        _postmortems.Reads.ShouldHaveSingleItem().ShouldBe([first.Id.Value, second.Id.Value], ignoreOrder: true);
    }

    [Fact]
    public async Task WhenTheIssueListIsSummarised_ReadsThePostmortemStatusesOnceForEveryIssueInTheBatch()
    {
        // Arrange
        CompletedIssue first = new IssueBuilder().WithIssueNumber(1).Completed();
        CompletedIssue second = new IssueBuilder().WithIssueNumber(2).Completed();
        await PersistAsync(first, second);

        // Act
        await CreateSut().GetIssueSummariesAsync(null, TestContext.Current.CancellationToken);

        // Assert
        _postmortems.Reads.ShouldHaveSingleItem().ShouldBe([first.Id.Value, second.Id.Value], ignoreOrder: true);
    }
}
