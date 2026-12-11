using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.ValueObjects.IssueLifecyclePathTests;

/// <summary>
/// A completed issue awaits its post-mortem while the record of its current terminal entry is still pending, or while
/// no record has landed within the decision window after it finished.
/// </summary>
public sealed class AwaitsPostmortem
{
    private static readonly DateTimeOffset FinishedAt = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    private static CompletedIssue Completed() => new IssueBuilder().WithCompletedAt(FinishedAt).Completed();

    private static PostmortemStatusInfo Record(string status, DateTimeOffset finishedAt) =>
        new(status, SkippedReason: null, FailureCategory: null, finishedAt);

    [Theory]
    [InlineData(PostmortemStatusTokens.Requested)]
    [InlineData(PostmortemStatusTokens.Claimed)]
    [InlineData(PostmortemStatusTokens.Running)]
    public void WhenTheCurrentRecordIsPending_IsTrueLongAfterTheWindow(string status)
    {
        // Act
        bool awaits = IssueLifecyclePath.AwaitsPostmortem(Completed(), Record(status, FinishedAt), FinishedAt.AddHours(18));

        // Assert
        awaits.ShouldBeTrue();
    }

    [Theory]
    [InlineData(PostmortemStatusTokens.Skipped)]
    [InlineData(PostmortemStatusTokens.Completed)]
    [InlineData(PostmortemStatusTokens.Failed)]
    public void WhenTheCurrentRecordHasEnded_IsFalseEvenInsideTheWindow(string status)
    {
        // Act
        bool awaits = IssueLifecyclePath.AwaitsPostmortem(Completed(), Record(status, FinishedAt), FinishedAt);

        // Assert
        awaits.ShouldBeFalse();
    }

    [Fact]
    public void WhenThereIsNoRecordJustInsideTheWindow_IsTrue()
    {
        // Act
        bool awaits = IssueLifecyclePath.AwaitsPostmortem(
            Completed(),
            postmortem: null,
            FinishedAt + IssueLifecyclePath.PostmortemDecisionWindow - TimeSpan.FromTicks(1));

        // Assert
        awaits.ShouldBeTrue();
    }

    [Fact]
    public void WhenThereIsNoRecordOnceTheWindowHasPassed_IsFalse()
    {
        // Act
        bool awaits = IssueLifecyclePath.AwaitsPostmortem(
            Completed(),
            postmortem: null,
            FinishedAt + IssueLifecyclePath.PostmortemDecisionWindow);

        // Assert
        awaits.ShouldBeFalse();
    }

    [Fact]
    public void WhenThePendingRecordBelongsToAnEarlierTerminalEntry_IsDecidedAsIfThereWereNoRecord()
    {
        // Act
        bool awaits = IssueLifecyclePath.AwaitsPostmortem(
            Completed(),
            Record(PostmortemStatusTokens.Requested, FinishedAt.AddDays(-1)),
            FinishedAt.AddHours(1));

        // Assert
        awaits.ShouldBeFalse();
    }

    [Fact]
    public void WhenTheIssueIsActive_IsFalseEvenWithAPendingRecordInsideTheWindow()
    {
        // Arrange
        Issue issue = new IssueBuilder().WithTransitionedAt(FinishedAt).InProgress();

        // Act
        bool awaits = IssueLifecyclePath.AwaitsPostmortem(
            issue,
            Record(PostmortemStatusTokens.Requested, FinishedAt),
            FinishedAt);

        // Assert
        awaits.ShouldBeFalse();
    }
}
