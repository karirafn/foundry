using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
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

public sealed class GetIssueSummaryAsync_FailingCheckNames : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly IIssueQueries _sut;

    public GetIssueSummaryAsync_FailingCheckNames()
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
            new StubWorkerRunQueries(),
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

    private async Task<IssueSummary> SummaryOfAsync(Issue issue)
    {
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        return (await _sut.GetIssueSummaryAsync(issue.Id, TestContext.Current.CancellationToken)).ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenReviewChecksStillFailing_ListsTheFailingCheckNamesInStoredOrder()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder()
            .WithChecksOutcome(new ChecksOutcome.StillFailing(
            [
                new FailingCheck("lint", "failure", null),
                new FailingCheck("build", "failure", "https://ci.example.test/build"),
            ]))
            .Review();

        // Act
        IssueSummary summary = await SummaryOfAsync(review);

        // Assert
        summary.FailingCheckNames.ShouldBe(["lint", "build"]);
    }

    [Fact]
    public async Task WhenReviewChecksInfrastructureFailed_ListsTheFailingCheckNames()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder()
            .WithChecksOutcome(new ChecksOutcome.InfrastructureFailed(
                [new FailingCheck("build", "ci_quota_exceeded", null, IsInfrastructureFailure: true)]))
            .Review();

        // Act
        IssueSummary summary = await SummaryOfAsync(review);

        // Assert
        summary.FailingCheckNames.ShouldBe(["build"]);
    }

    [Fact]
    public async Task WhenAFailingCheckNameRepeats_ListsItOnceAtItsFirstPosition()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder()
            .WithChecksOutcome(new ChecksOutcome.StillFailing(
            [
                new FailingCheck("test", "failure", null),
                new FailingCheck("lint", "failure", null),
                new FailingCheck("test", "timed_out", null),
                new FailingCheck("Lint", "failure", null),
            ]))
            .Review();

        // Act
        IssueSummary summary = await SummaryOfAsync(review);

        // Assert
        summary.FailingCheckNames.ShouldBe(["test", "lint", "Lint"]);
    }

    [Fact]
    public async Task WhenReviewChecksStillFailingWithNoIdentifiedCheck_ListsNoNames()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().WithChecksOutcome(new ChecksOutcome.StillFailing([])).Review();

        // Act
        IssueSummary summary = await SummaryOfAsync(review);

        // Assert
        summary.FailingCheckNames.ShouldNotBeNull().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenReviewChecksPassed_HasNoFailingCheckNames()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder().WithChecksOutcome(new ChecksOutcome.Passed()).Review();

        // Act
        IssueSummary summary = await SummaryOfAsync(review);

        // Assert
        summary.FailingCheckNames.ShouldBeNull();
    }

    [Fact]
    public async Task WhenNotInReview_HasNoFailingCheckNames()
    {
        // Arrange
        MarkReadyPendingIssue markReadyPending = new IssueBuilder()
            .WithChecksOutcome(new ChecksOutcome.StillFailing([new FailingCheck("lint", "failure", null)]))
            .MarkReadyPending();

        // Act
        IssueSummary summary = await SummaryOfAsync(markReadyPending);

        // Assert
        summary.FailingCheckNames.ShouldBeNull();
    }
}
