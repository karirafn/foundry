using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

public sealed class NeverUsed : IssueMetricsQueriesFixture
{
    private static IssueNeverUsedTokens List(IssueLifecycleMetrics metrics, IssueMetricDefinition definition) =>
        metrics.NeverUsed.Single(list => list.Definition == definition);

    [Fact]
    public async Task AStateEnteredOnlyBeforeTheWindowIsUnusedInTheWindowButNotEver()
    {
        // Arrange
        DateTimeOffset before = WindowStart.AddDays(-1);
        ChecksPendingIssue checksPending = await ChecksPendingAsync(NewIssue(at: before).FreshQueued(), before);
        await ToReviewAsync(checksPending, new ChecksOutcome.Passed(), T0);

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueNeverUsedTokens window = List(metrics, IssueMetricIds.NeverUsedStatesInWindow);
        IssueNeverUsedTokens ever = List(metrics, IssueMetricIds.NeverUsedStatesEver);
        window.Tokens.ShouldContain("checks_pending");
        window.Tokens.ShouldNotContain("review");
        ever.Tokens.ShouldNotContain("checks_pending");
        ever.Tokens.ShouldContain("branch_diverged");
        (window.DeclaredCount, ever.DeclaredCount).ShouldBe((29, 29));
    }

    [Fact]
    public async Task CausesAreListedAsStatePairs()
    {
        // Arrange
        DateTimeOffset before = WindowStart.AddDays(-1);
        ChecksPendingIssue checksPending = await ChecksPendingAsync(NewIssue(at: before).FreshQueued(), before);
        await ToReviewAsync(checksPending, new ChecksOutcome.Passed(), T0);

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueNeverUsedTokens window = List(metrics, IssueMetricIds.NeverUsedCausesInWindow);
        IssueNeverUsedTokens ever = List(metrics, IssueMetricIds.NeverUsedCausesEver);
        window.Tokens.ShouldContain("checks_pending:after_run");
        window.Tokens.ShouldContain("rebase_pending:after_run");
        window.Tokens.ShouldNotContain("review:passed");
        ever.Tokens.ShouldNotContain("checks_pending:after_run");
        ever.Tokens.ShouldContain("rebase_pending:catch_up");
        ever.Tokens.Count.ShouldBe(ever.DeclaredCount - 3);
    }
}
