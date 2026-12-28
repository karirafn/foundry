using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared.Infrastructure.Outbox;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Features.ProviderReactions.ProviderPullRequestHeadMovedHandlerTests;

// A pushed restore of allowed files needs no handler of its own: its push moves the pull request head, and the existing
// head-moved path returns the issue to the checks gate. Delivered through the real relay and processor.
public sealed class WhenARestorePushMovesTheHead : IAsyncDisposable
{
    private const int IssueNumber = 503;
    private const string VerifiedHead = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    private readonly FoundryWebAppFactory _factory;

    public WhenARestorePushMovesTheHead()
    {
        _factory = new FoundryWebAppFactory();
        _ = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task AReviewIssueWithGateRevertedFiles_ReturnsToChecksPendingWithFreshFixBudgetsAndNoPersonFeedback()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        ReviewIssue review = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(IssueNumber)
            .WithGateRevertedPaths(["src/wwwroot/fonts/Archivo latin.woff2"])
            .ChecksPendingFromFixChecks()
            .ToReviewMarkedReady(new ChecksOutcome.Passed(), VerifiedHead, DateTimeOffset.UtcNow);
        review.ChecksFixAttempts.ShouldBe(1);

        using (IServiceScope seedScope = _factory.Services.CreateScope())
        {
            DbContext seedContext = seedScope.ServiceProvider.GetRequiredService<DbContext>();
            seedContext.Set<Issue>().Add(review);
            seedContext.Set<OutboxMessage>().Add(OutboxMessage.Create(
                new ProviderPullRequestHeadMoved(repositoryId, IssueNumber),
                DateTimeOffset.UtcNow.AddMinutes(-1)));
            await seedContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act
        await _factory.Services.GetRequiredService<OutboxRelayService>().TickForTest(TestContext.Current.CancellationToken);

        // Assert
        using IServiceScope assertScope = _factory.Services.CreateScope();
        ChecksPendingIssue checksPending = await assertScope.ServiceProvider.GetRequiredService<DbContext>().Set<Issue>()
            .OfType<ChecksPendingIssue>()
            .SingleAsync(i => i.MonitoredRepositoryId == repositoryId, TestContext.Current.CancellationToken);
        checksPending.ShouldSatisfyAllConditions(
            () => checksPending.Reason.ShouldBeOfType<ChecksPendingReason.HeadMoved>(),
            () => checksPending.HasPersonFeedback.ShouldBeFalse(),
            () => checksPending.ChecksFixAttempts.ShouldBe(0),
            () => checksPending.ReviewFixAttempts.ShouldBe(0),
            () => checksPending.GateRevertedPaths.ShouldBeEmpty());
    }
}
