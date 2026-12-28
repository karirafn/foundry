using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.RunChecksAgainHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private const string VerifiedHead = "0123456789abcdef0123456789abcdef01234567";

    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly FakeChecksRuns _checksRuns = new();

    public HandleAsync()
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

    private async Task<TIssue> SeedAsync<TIssue>(TIssue issue)
        where TIssue : Issue
    {
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        return issue;
    }

    private static IssueBuilder CouldNotRunReview() =>
        new IssueBuilder()
            .WithMonitoredRepositoryId(RepositoryId)
            .WithChecksOutcome(new ChecksOutcome.InfrastructureFailed(
                [new FailingCheck(".foundry/checks.sh", "could_not_run", null, IsInfrastructureFailure: true)]))
            .WithVerifiedHeadSha(VerifiedHead);

    private RunChecksAgain.Handler CreateSut() => new(_dbContext, _checksRuns, _checksRuns, new Foundry.UnitTests.Modules.Issues.Features.TriageActionHandlerTests.StubIssueQueries());

    private Task<Result<IssueDetail>> RunAsync(Issue issue) =>
        CreateSut().HandleAsync(new RunChecksAgain.Command(issue.Id), TestContext.Current.CancellationToken);

    [Fact]
    public async Task WhenTheChecksOfTheVerifiedHeadCouldNotRun_QueuesThatRunAgainAndLeavesTheIssueInReview()
    {
        // Arrange
        _checksRuns.Finished(RepositoryId, VerifiedHead, new ChecksRunResult.CouldNotRun(ChecksRunFault.CommandNotFound));
        ReviewIssue review = await SeedAsync(CouldNotRunReview().Review());

        // Act
        Result<IssueDetail> result = await RunAsync(review);

        // Assert
        result.ShouldBeOfType<Result<IssueDetail>.Success>();
        _checksRuns.RanAgain.ShouldHaveSingleItem();
        (await _dbContext.Set<Issue>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<ReviewIssue>();
    }

    [Fact]
    public async Task WhenTheRunOfTheVerifiedHeadDidNotEndCouldNotRun_IsAChecksRunNotRerunnableError()
    {
        // Arrange
        _checksRuns.Finished(RepositoryId, VerifiedHead, new ChecksRunResult.Failed(1));
        ReviewIssue review = await SeedAsync(CouldNotRunReview().Review());

        // Act
        Result<IssueDetail> result = await RunAsync(review);

        // Assert
        result.ShouldBeOfType<Result<IssueDetail>.Failure>().Error.Code.ShouldBe(IssueErrors.ChecksRunNotRerunnableCode);
        _checksRuns.RanAgain.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheVerifiedHeadHasNoChecksRun_IsAWrongStateError()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(CouldNotRunReview().Review());

        // Act
        Result<IssueDetail> result = await RunAsync(review);

        // Assert
        result.ShouldBeOfType<Result<IssueDetail>.Failure>().Error.Code.ShouldBe(IssueErrors.WrongStateCode);
    }

    [Fact]
    public async Task WhenTheChecksStillFail_IsAWrongStateError()
    {
        // Arrange
        _checksRuns.Finished(RepositoryId, VerifiedHead, new ChecksRunResult.CouldNotRun(ChecksRunFault.CommandNotFound));
        ReviewIssue review = await SeedAsync(CouldNotRunReview()
            .WithChecksOutcome(new ChecksOutcome.StillFailing([new FailingCheck(".foundry/checks.sh", "failure", null)]))
            .Review());

        // Act
        Result<IssueDetail> result = await RunAsync(review);

        // Assert
        result.ShouldBeOfType<Result<IssueDetail>.Failure>().Error.Code.ShouldBe(IssueErrors.WrongStateCode);
        _checksRuns.RanAgain.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheIssueIsNotInReview_IsAWrongStateError()
    {
        // Arrange
        _checksRuns.Finished(RepositoryId, VerifiedHead, new ChecksRunResult.CouldNotRun(ChecksRunFault.CommandNotFound));
        ChecksPendingIssue checksPending = await SeedAsync(CouldNotRunReview().ChecksPending());

        // Act
        Result<IssueDetail> result = await RunAsync(checksPending);

        // Assert
        result.ShouldBeOfType<Result<IssueDetail>.Failure>().Error.Code.ShouldBe(IssueErrors.WrongStateCode);
    }

    [Fact]
    public async Task WhenTheIssueDoesNotExist_IsANotFoundError()
    {
        // Act
        Result<IssueDetail> result = await CreateSut().HandleAsync(
            new RunChecksAgain.Command(IssueId.New()),
            TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<Result<IssueDetail>.Failure>().Error.Code.ShouldBe(IssueErrors.NotFoundCode);
    }
}
