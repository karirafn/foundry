using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Features.RebaseGate;

// Handlers have no HTTP endpoint — dispatched through the integration-event pipeline.
// These tests resolve handlers from DI and call them directly against the real wired SQLite context.
public sealed class WhenRebaseResolved : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory;

    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    public WhenRebaseResolved()
    {
        _factory = new FoundryWebAppFactory();
        _ = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    private async Task<RebasePendingIssue> SeedRebasePendingIssueAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        RebasePendingIssue rebasePending = new IssueBuilder()
            .WithMonitoredRepositoryId(RepositoryId)
            .WithIssueNumber(1)
            .WithTitle("Rebase pending issue")
            .WithBranchName("feat/1-test")
            .WithPullRequestUrl("https://github.com/owner/repo/pull/1")
            .WithFeedbackCutoffAt(DateTimeOffset.UtcNow.AddDays(1))
            .RebasePending();

        dbContext.Set<Issue>().Add(rebasePending);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return rebasePending;
    }

    private async Task HandleAsync<TEvent>(TEvent @event)
        where TEvent : IIntegrationEvent
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        IIntegrationEventHandler<TEvent> handler =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<TEvent>>();
        await handler.HandleAsync(@event, TestContext.Current.CancellationToken);
    }

    private async Task<Issue?> LoadAsync(RebasePendingIssue seeded)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        return await dbContext.Set<Issue>()
            .FirstOrDefaultAsync(i => i.Id == seeded.Id, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task SkippedOutcome_IsPersistedOnChecksPending()
    {
        // Arrange
        RebasePendingIssue rebasePending = await SeedRebasePendingIssueAsync();

        // Act
        await HandleAsync(new RebaseResolved(RepositoryId, 1, "skipped", RebaseSkipReasons.ProviderError));

        // Assert
        ChecksPendingIssue checksPending = (await LoadAsync(rebasePending)).ShouldBeOfType<ChecksPendingIssue>();
        checksPending.RebaseOutcome.ShouldBe(new RebaseOutcome.Skipped(RebaseSkipReasons.ProviderError));
    }

    [Fact]
    public async Task BeforeReadyRebaseThatFellBehind_IsPersistedIntoReviewWithItsSpentRound()
    {
        // Arrange
        RebasePendingIssue rebasePending = await SeedRebasePendingIssueAsync();
        await HandleAsync(new RebaseResolved(RepositoryId, 1, "skipped", RebaseSkipReasons.ProviderError));
        await HandleAsync(new ChecksVerdictResolved(RepositoryId, 1, "passed", [], "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e"));
        await HandleAsync(new PullRequestMarkedReady(RepositoryId, 1, "https://github.com/owner/repo/pull/1"));

        // Act
        await HandleAsync(new RebaseResolved(RepositoryId, 1, "skipped", RebaseSkipReasons.FellBehind));

        // Assert
        ReviewIssue review = (await LoadAsync(rebasePending)).ShouldBeOfType<ReviewIssue>();
        review.ShouldSatisfyAllConditions(
            () => review.RebaseOutcome.ShouldBe(new RebaseOutcome.Skipped(RebaseSkipReasons.FellBehind)),
            () => review.ChecksOutcome.ShouldBeOfType<ChecksOutcome.Passed>(),
            () => review.VerifiedHeadSha.ShouldBe("4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e"),
            () => review.BeforeReadyRounds.ShouldBe(1));
    }

    [Fact]
    public async Task BeforeReadyRebaseOnAnUnmarkedPullRequest_IsPersistedIntoMarkReadyPendingThenReview()
    {
        // Arrange
        RebasePendingIssue rebasePending = await SeedRebasePendingIssueAsync();
        await HandleAsync(new RebaseResolved(RepositoryId, 1, "skipped", RebaseSkipReasons.ProviderError));
        await HandleAsync(new ChecksVerdictResolved(RepositoryId, 1, "passed", [], "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e"));
        await HandleAsync(new RebaseResolved(RepositoryId, 1, "skipped", RebaseSkipReasons.FellBehind));
        MarkReadyPendingIssue pending = (await LoadAsync(rebasePending)).ShouldBeOfType<MarkReadyPendingIssue>();

        // Act
        await HandleAsync(new MarkReadyResolved(RepositoryId, 1, Marked: true));

        // Assert
        ReviewIssue review = (await LoadAsync(rebasePending)).ShouldBeOfType<ReviewIssue>();
        review.ShouldSatisfyAllConditions(
            () => pending.RebaseOutcome.ShouldBe(new RebaseOutcome.Skipped(RebaseSkipReasons.FellBehind)),
            () => review.RebaseOutcome.ShouldBe(new RebaseOutcome.Skipped(RebaseSkipReasons.FellBehind)),
            () => review.IsPullRequestMarkedReady.ShouldBeTrue(),
            () => review.BeforeReadyRounds.ShouldBe(1));
    }

    [Fact]
    public async Task PullRequestClosedWhileRebasePending_FailsTheIssue()
    {
        // Arrange
        RebasePendingIssue rebasePending = await SeedRebasePendingIssueAsync();

        // Act
        await HandleAsync(new ProviderPullRequestClosed(RepositoryId, 1));

        // Assert
        (await LoadAsync(rebasePending)).ShouldBeOfType<ContinuableFailedIssue>();
    }
}
