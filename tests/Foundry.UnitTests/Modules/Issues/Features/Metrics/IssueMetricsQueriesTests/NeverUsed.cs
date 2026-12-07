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
    public async Task AStateEnteredOnlyBeforeTheWindowIsListedBeyondEverButNotEver()
    {
        // Arrange
        DateTimeOffset before = WindowStart.AddDays(-1);
        ChecksPendingIssue checksPending = await ChecksPendingAsync(NewIssue(at: before).FreshQueued(), before);
        await ToReviewAsync(checksPending, new ChecksOutcome.Passed(), T0);

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueNeverUsedTokens beyondEver = List(metrics, IssueMetricIds.NeverUsedStatesWindowBeyondEver);
        IssueNeverUsedTokens ever = List(metrics, IssueMetricIds.NeverUsedStatesEver);
        beyondEver.Tokens.ShouldContain("checks_pending");
        beyondEver.Tokens.ShouldNotContain("review");
        beyondEver.Tokens.ShouldNotContain("branch_diverged");
        ever.Tokens.ShouldNotContain("checks_pending");
        ever.Tokens.ShouldContain("branch_diverged");
        (beyondEver.DeclaredCount, ever.DeclaredCount).ShouldBe((29, 29));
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
        IssueNeverUsedTokens beyondEver = List(metrics, IssueMetricIds.NeverUsedCausesWindowBeyondEver);
        IssueNeverUsedTokens ever = List(metrics, IssueMetricIds.NeverUsedCausesEver);
        beyondEver.Tokens.ShouldContain("checks_pending:after_run");
        beyondEver.Tokens.ShouldContain("rebase_pending:after_run");
        beyondEver.Tokens.ShouldNotContain("rebase_pending:catch_up");
        beyondEver.Tokens.ShouldNotContain("review:passed");
        ever.Tokens.ShouldNotContain("checks_pending:after_run");
        ever.Tokens.ShouldContain("rebase_pending:catch_up");
        ever.Tokens.Count.ShouldBe(ever.DeclaredCount - 3);
    }
}
