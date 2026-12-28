using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.IssuesModuleTests;

public sealed class GetChecksPendingIssuesAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly IIssuePollQueries _sut;
    private readonly MonitoredRepositoryId _repositoryId = MonitoredRepositoryId.New();

    public GetChecksPendingIssuesAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _sut = new IssuePollQueries(_dbContext, new NullGlobalSettingsQueries());
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private const string RedHead = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    private void Seed(ChecksPendingIssue issue)
    {
        _dbContext.Set<Issue>().Add(issue);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
    }

    private IssueBuilder Builder(int number) =>
        new IssueBuilder()
            .WithMonitoredRepositoryId(_repositoryId)
            .WithIssueNumber(number)
            .WithPullRequestUrl($"https://github.com/owner/repo/pull/{number + 100}");

    [Fact]
    public async Task ReportsTheHeadEachInfrastructureRetryWasSpentOn()
    {
        // Arrange
        DateTimeOffset retriedAt = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        Seed(Builder(1).ChecksPending().RecordInfrastructureChecksRetried(RedHead, retriedAt));
        Seed(Builder(2).ChecksPending());

        // Act
        IReadOnlyList<ChecksPendingIssueInfo> issues = await _sut.GetChecksPendingIssuesAsync(_repositoryId, TestContext.Current.CancellationToken);

        // Assert
        issues.ShouldSatisfyAllConditions(
            () => issues.Single(i => i.IssueNumber == 1).InfrastructureChecksRetryHeadSha.ShouldBe(RedHead),
            () => issues.Single(i => i.IssueNumber == 1).ChecksRetriedAt.ShouldBe(retriedAt),
            () => issues.Single(i => i.IssueNumber == 2).InfrastructureChecksRetryHeadSha.ShouldBeNull());
    }

    [Fact]
    public async Task ReportsTheHeadEachRerunBeforeFixWasSpentOn()
    {
        // Arrange
        Seed(Builder(1).ChecksPending().RecordFixChecksRetried(RedHead, new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero)));
        Seed(Builder(2).ChecksPending());

        // Act
        IReadOnlyList<ChecksPendingIssueInfo> issues = await _sut.GetChecksPendingIssuesAsync(_repositoryId, TestContext.Current.CancellationToken);

        // Assert
        issues.ShouldSatisfyAllConditions(
            () => issues.Single(i => i.IssueNumber == 1).FixChecksRetryHeadSha.ShouldBe(RedHead),
            () => issues.Single(i => i.IssueNumber == 2).FixChecksRetryHeadSha.ShouldBeNull());
    }

    [Fact]
    public async Task ReportsWhetherTheFixBudgetIsSpent()
    {
        // Arrange
        DateTimeOffset now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        IReadOnlyList<FailingCheck> failing = [new FailingCheck("ci/build", "failure", null)];
        Seed(Builder(1)
            .ChecksPending()
            .FixChecks(failing, now, RedHead)
            .Claim(WorkerRunId.New(), now)
            .MarkUnchangedRebasePending(now, now)
            .MarkChecksPending(new RebaseOutcome.UpToDate(), now));
        Seed(Builder(2).ChecksPending());

        // Act
        IReadOnlyList<ChecksPendingIssueInfo> issues = await _sut.GetChecksPendingIssuesAsync(_repositoryId, TestContext.Current.CancellationToken);

        // Assert
        issues.ShouldSatisfyAllConditions(
            () => issues.Single(i => i.IssueNumber == 1).ChecksFixBudgetSpent.ShouldBeTrue(),
            () => issues.Single(i => i.IssueNumber == 2).ChecksFixBudgetSpent.ShouldBeFalse());
    }
}
