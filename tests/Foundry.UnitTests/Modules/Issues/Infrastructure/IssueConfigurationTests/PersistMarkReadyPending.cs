using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Infrastructure.IssueConfigurationTests;

public sealed class PersistMarkReadyPending : IAsyncDisposable
{
    private const string Head = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public PersistMarkReadyPending()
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
    public async Task WhenMarkReadyPending_FieldsRoundTripUnderItsDiscriminator()
    {
        // Arrange
        DateTimeOffset feedbackCutoffAt = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        RebaseOutcome rebaseOutcome = new RebaseOutcome.Skipped("provider-error");
        MergeOutcome mergeOutcome = new MergeOutcome.Skipped(MergeSkipReasons.CatchUpFailed);
        MergePendingIssue source = new IssueBuilder()
            .WithIssueNumber(300)
            .WithBranchName("feat/300-mark-ready")
            .WithPullRequestUrl("https://github.com/owner/repo/pull/300")
            .WithFeedbackCutoffAt(feedbackCutoffAt)
            .WithRebaseOutcome(rebaseOutcome)
            .WithVerifiedHeadSha(Head)
            .MergePending();
        MarkReadyPendingIssue pending = MarkReadyPendingIssue.FromMergePending(source, mergeOutcome, source.EnteredStateAt);

        _dbContext.Set<Issue>().Add(pending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        Issue? result = await _dbContext.Set<Issue>().FindAsync([pending.Id], TestContext.Current.CancellationToken);
        string state = await _dbContext.Set<Issue>()
            .Select(i => EF.Property<string>(i, "state"))
            .SingleAsync(TestContext.Current.CancellationToken);

        // Assert
        MarkReadyPendingIssue reloaded = result.ShouldBeOfType<MarkReadyPendingIssue>();
        reloaded.ShouldSatisfyAllConditions(
            () => state.ShouldBe("mark_ready_pending"),
            () => reloaded.WorkerRunId.ShouldBe(pending.WorkerRunId),
            () => reloaded.BranchName.ShouldBe("feat/300-mark-ready"),
            () => reloaded.PullRequestUrl.ShouldBe("https://github.com/owner/repo/pull/300"),
            () => reloaded.FeedbackCutoffAt.ShouldBe(feedbackCutoffAt),
            () => reloaded.ChecksOutcome.ShouldBeOfType<ChecksOutcome.Passed>(),
            () => reloaded.RebaseOutcome.ShouldBe(rebaseOutcome),
            () => reloaded.VerifiedHeadSha.ShouldBe(Head),
            () => reloaded.MergeOutcome.ShouldBe(mergeOutcome),
            () => reloaded.EnteredStateAt.ShouldBe(pending.EnteredStateAt));
    }

    [Fact]
    public async Task WhenAMarkReadyPendingRowLacksItsPullRequest_TheCheckConstraintRejectsIt()
    {
        // Arrange
        MarkReadyPendingIssue pending = new IssueBuilder().WithIssueNumber(301).MarkReadyPending();
        _dbContext.Set<Issue>().Add(pending);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        Exception? thrown = await Record.ExceptionAsync(() => _dbContext.Database.ExecuteSqlRawAsync(
            "UPDATE issues SET pull_request_url = NULL WHERE state = 'mark_ready_pending'",
            TestContext.Current.CancellationToken));

        // Assert
        thrown.ShouldBeOfType<SqliteException>().Message.ShouldContain("ck_issues_mark_ready_pending_fields");
    }
}
