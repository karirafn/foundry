using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

public sealed class FinishedIssues : IssueMetricsQueriesFixture
{
    [Fact]
    public async Task WithoutASince_CountsEveryIssueInATerminalState()
    {
        // Arrange
        await AddAsync(NewIssue().Completed());
        await AddAsync(NewIssue().PublishFailed());
        await AddAsync(NewIssue().WithFailureCategory(FailureCategory.NonZeroExit).Failed());
        await AddAsync(NewIssue().FreshQueued());
        await AddAsync(NewIssue().InProgress());

        // Act
        int count = await CountFinishedAsync(since: null);

        // Assert
        count.ShouldBe(3);
    }

    [Fact]
    public async Task WithASince_CountsTheIssuesThatEnteredTheirTerminalStateAtOrAfterIt()
    {
        // Arrange
        DateTimeOffset since = T0.AddHours(1);
        await AddAsync(NewIssue().WithCompletedAt(since.AddTicks(-1)).Completed());
        await AddAsync(NewIssue().WithCompletedAt(since).Completed());
        await AddAsync(NewIssue().WithFailedAt(since.AddHours(1)).PublishFailed());

        // Act
        int count = await CountFinishedAsync(since);

        // Assert
        count.ShouldBe(2);
    }

    [Fact]
    public async Task AFailureThatStillRetriesAutomaticallyIsNotFinished()
    {
        // Arrange
        await AddAsync(NewIssue().WithFailureCategory(FailureCategory.ProviderUnreachable).Failed());

        // Act
        int count = await CountFinishedAsync(since: null, consecutiveTransientRuns: 1);

        // Assert
        count.ShouldBe(0);
    }

    [Fact]
    public async Task AFailureWhoseAutomaticRetriesRanOutIsFinished()
    {
        // Arrange
        FailureCategory category = FailureCategory.ProviderUnreachable;
        await AddAsync(NewIssue().WithFailureCategory(category).Failed());

        // Act
        int count = await CountFinishedAsync(since: null, consecutiveTransientRuns: category.AutomaticRetry!.MaxRetries);

        // Assert
        count.ShouldBe(1);
    }
}
