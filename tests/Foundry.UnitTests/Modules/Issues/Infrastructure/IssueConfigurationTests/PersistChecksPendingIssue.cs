using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Infrastructure.IssueConfigurationTests;

public sealed class PersistChecksPendingIssue : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public PersistChecksPendingIssue()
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
    public async Task WhenChecksPendingTransitioned_CanBeReloadedAsChecksPendingIssueWithAllFields()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        DateTimeOffset feedbackCutoffAt = new DateTimeOffset(2026, 5, 31, 12, 0, 0, TimeSpan.Zero);
        ChecksPendingIssue checksPending = new IssueBuilder()
            .WithIssueNumber(42)
            .WithTitle("Checks pending issue")
            .WithLabels([])
            .WithWorkerRunId(workerRunId)
            .WithBranchName("feat/issue-42")
            .WithPullRequestUrl("https://github.com/owner/repo/pull/1")
            .WithFeedbackCutoffAt(feedbackCutoffAt)
            .ChecksPending();

        _dbContext.Set<Issue>().Add(checksPending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Issue? result = await _dbContext
            .Set<Issue>()
            .FindAsync([checksPending.Id], TestContext.Current.CancellationToken);

        // Assert
        ChecksPendingIssue reloaded = result.ShouldBeOfType<ChecksPendingIssue>();
        reloaded.ShouldSatisfyAllConditions(
            () => reloaded.WorkerRunId.ShouldBe(workerRunId),
            () => reloaded.BranchName.ShouldBe("feat/issue-42"),
            () => reloaded.PullRequestUrl.ShouldBe("https://github.com/owner/repo/pull/1"),
            () => reloaded.FeedbackCutoffAt.ShouldBe(feedbackCutoffAt),
            () => reloaded.Author.Value.ShouldBe("octocat"));
    }

    [Fact]
    public async Task WhenChecksPendingTransitioned_EnteredChecksPendingAtIsPersisted()
    {
        // Arrange
        ChecksPendingIssue checksPending = new IssueBuilder()
            .WithIssueNumber(43)
            .WithTitle("Checks pending with entry time")
            .WithLabels([])
            .WithBranchName("feat/issue-43")
            .WithPullRequestUrl("https://github.com/owner/repo/pull/2")
            .ChecksPending();

        DateTimeOffset savedAt = checksPending.EnteredChecksPendingAt;

        _dbContext.Set<Issue>().Add(checksPending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Issue? result = await _dbContext
            .Set<Issue>()
            .FindAsync([checksPending.Id], TestContext.Current.CancellationToken);

        // Assert
        ChecksPendingIssue reloaded = result.ShouldBeOfType<ChecksPendingIssue>();
        reloaded.EnteredChecksPendingAt.ShouldBe(savedAt);
    }

    [Fact]
    public async Task WhenChecksPendingAfterHeadMoved_ReasonIsPersisted()
    {
        // Arrange
        ChecksPendingIssue checksPending = new IssueBuilder()
            .WithIssueNumber(44)
            .WithTitle("Checks pending after head moved")
            .WithLabels([])
            .Review()
            .RecheckAfterHeadMoved(DateTimeOffset.UtcNow);

        _dbContext.Set<Issue>().Add(checksPending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Issue? result = await _dbContext
            .Set<Issue>()
            .FindAsync([checksPending.Id], TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<ChecksPendingIssue>().Reason.ShouldBe(new ChecksPendingReason.HeadMoved());
    }

    [Fact]
    public async Task WhenChecksPendingAfterChecksRerun_ReasonIsPersisted()
    {
        // Arrange
        ChecksPendingIssue checksPending = new IssueBuilder()
            .WithIssueNumber(45)
            .WithTitle("Checks pending after a checks rerun")
            .WithLabels([])
            .WithChecksOutcome(new ChecksOutcome.StillFailing([]))
            .Review()
            .RecheckAfterChecksPassed(DateTimeOffset.UtcNow)
            .ShouldNotBeNull();

        _dbContext.Set<Issue>().Add(checksPending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Issue? result = await _dbContext
            .Set<Issue>()
            .FindAsync([checksPending.Id], TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<ChecksPendingIssue>().Reason.ShouldBe(new ChecksPendingReason.ChecksRerun());
    }

    [Fact]
    public async Task WhenAChecksRetryIsOwed_TheRetryHeadIsPersisted()
    {
        // Arrange
        const string redHead = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";
        IReadOnlyList<FailingCheck> failing = [new FailingCheck("ci/build", "failure", null)];
        ChecksPendingIssue checksPending = new IssueBuilder()
            .WithIssueNumber(46)
            .WithLabels([])
            .ChecksPending()
            .FixChecks(failing, DateTimeOffset.UtcNow, redHead)
            .Claim(WorkerRunId.New(), DateTimeOffset.UtcNow)
            .MarkUnchangedRebasePending(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
            .MarkChecksPending(new RebaseOutcome.UpToDate(), DateTimeOffset.UtcNow);

        _dbContext.Set<Issue>().Add(checksPending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Issue? result = await _dbContext
            .Set<Issue>()
            .FindAsync([checksPending.Id], TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<ChecksPendingIssue>().OwedChecksRetryHeadSha.ShouldBe(redHead);
    }

    [Fact]
    public async Task WhenTheChecksWereRetried_TheRetryTimeIsPersisted()
    {
        // Arrange
        const string redHead = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";
        DateTimeOffset retriedAt = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
        IReadOnlyList<FailingCheck> failing = [new FailingCheck("ci/build", "failure", null)];
        ChecksPendingIssue checksPending = new IssueBuilder()
            .WithIssueNumber(47)
            .WithLabels([])
            .ChecksPending()
            .FixChecks(failing, DateTimeOffset.UtcNow, redHead)
            .Claim(WorkerRunId.New(), DateTimeOffset.UtcNow)
            .MarkUnchangedRebasePending(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
            .MarkChecksPending(new RebaseOutcome.UpToDate(), DateTimeOffset.UtcNow)
            .RecordChecksRetried(redHead, retriedAt);

        _dbContext.Set<Issue>().Add(checksPending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Issue? result = await _dbContext
            .Set<Issue>()
            .FindAsync([checksPending.Id], TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<ChecksPendingIssue>().ChecksRetriedAt.ShouldBe(retriedAt);
    }

    [Fact]
    public async Task WhenAnInfrastructureRetryWasSpent_ItsHeadIsPersisted()
    {
        // Arrange
        const string redHead = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";
        ChecksPendingIssue checksPending = new IssueBuilder()
            .WithIssueNumber(48)
            .WithLabels([])
            .ChecksPending()
            .RecordInfrastructureChecksRetried(redHead, DateTimeOffset.UtcNow);

        _dbContext.Set<Issue>().Add(checksPending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Issue? result = await _dbContext
            .Set<Issue>()
            .FindAsync([checksPending.Id], TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<ChecksPendingIssue>().InfrastructureChecksRetryHeadSha.ShouldBe(redHead);
    }

    [Fact]
    public async Task WhenTheRowHasNoInfrastructureRetryHead_ReadsAsNoRetrySpent()
    {
        // Arrange
        const string head = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";
        ChecksPendingIssue checksPending = new IssueBuilder()
            .WithIssueNumber(49)
            .WithLabels([])
            .ChecksPending();

        _dbContext.Set<Issue>().Add(checksPending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Issue? result = await _dbContext
            .Set<Issue>()
            .FindAsync([checksPending.Id], TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<ChecksPendingIssue>().CanRetryInfrastructureFor(head).ShouldBeTrue();
    }

    [Fact]
    public async Task WhenARerunBeforeFixWasSpent_ItsHeadIsPersisted()
    {
        // Arrange
        const string redHead = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";
        ChecksPendingIssue checksPending = new IssueBuilder()
            .WithIssueNumber(50)
            .WithLabels([])
            .ChecksPending()
            .RecordFixChecksRetried(redHead, DateTimeOffset.UtcNow);

        _dbContext.Set<Issue>().Add(checksPending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Issue? result = await _dbContext
            .Set<Issue>()
            .FindAsync([checksPending.Id], TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<ChecksPendingIssue>().FixChecksRetryHeadSha.ShouldBe(redHead);
    }

    [Fact]
    public async Task WhenTheRowHasNoRerunBeforeFixHead_ReadsAsNoRerunSpent()
    {
        // Arrange
        const string head = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";
        ChecksPendingIssue checksPending = new IssueBuilder()
            .WithIssueNumber(51)
            .WithLabels([])
            .ChecksPending();

        _dbContext.Set<Issue>().Add(checksPending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Issue? result = await _dbContext
            .Set<Issue>()
            .FindAsync([checksPending.Id], TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<ChecksPendingIssue>().CanRetryBeforeFixFor(head).ShouldBeTrue();
    }
}
