using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.ValueObjects.IssueLifecyclePathTests;

/// <summary>
/// The path ends with the post-mortem queue wait and the Post-mortem step. A live issue, or a finished one whose record
/// has not landed, reads the current Self-improvement setting; a finished issue's own record decides otherwise.
/// </summary>
public sealed class PostmortemSteps
{
    private static readonly RepositoryLifecycleSettings AllOn = new(
        RebaseAfterRun: true,
        ReviewPullRequests: true,
        MergeWhenChecksPass: true);

    [Fact]
    public void WhenBuilt_ThePathEndsWithMergeDoneThePostmortemQueueAndPostmortem()
    {
        // Arrange
        Issue issue = new IssueBuilder().InProgress();

        // Act
        IReadOnlyList<LifecyclePathStep> path = For(issue, selfImprovementEnabled: true, record: null);

        // Assert
        path.TakeLast(4).Select(s => (s.Step, s.Actor)).ShouldBe(
        [
            (IssueLifecycleStep.Merge, LifecycleActor.Code),
            (IssueLifecycleStep.Done, LifecycleActor.Code),
            (IssueLifecycleStep.PostmortemQueued, LifecycleActor.Code),
            (IssueLifecycleStep.Postmortem, LifecycleActor.Claude),
        ]);
    }

    [Theory]
    [InlineData(true, LifecycleStepStatus.Upcoming)]
    [InlineData(false, LifecycleStepStatus.Off)]
    public void WhenTheIssueIsLive_BothStepsFollowTheSetting(bool selfImprovementEnabled, LifecycleStepStatus expected)
    {
        // Arrange
        Issue issue = new IssueBuilder().InProgress();

        // Act
        IReadOnlyList<LifecyclePathStep> path = For(issue, selfImprovementEnabled, record: null);

        // Assert
        PostmortemStatuses(path).ShouldBe((expected, expected));
    }

    [Theory]
    [InlineData(true, LifecycleStepStatus.Upcoming)]
    [InlineData(false, LifecycleStepStatus.Off)]
    public void WhenAFinishedIssueHasNoRecord_BothStepsFollowTheSetting(
        bool selfImprovementEnabled,
        LifecycleStepStatus expected)
    {
        // Arrange
        Issue issue = new IssueBuilder().Completed();

        // Act
        IReadOnlyList<LifecyclePathStep> path = For(issue, selfImprovementEnabled, record: null);

        // Assert
        PostmortemStatuses(path).ShouldBe((expected, expected));
    }

    public static TheoryData<string, LifecycleStepStatus, LifecyclePhase?, LifecycleStepStatus, LifecyclePhase?> Records => new()
    {
        { PostmortemStatusTokens.Skipped, LifecycleStepStatus.Skipped, null, LifecycleStepStatus.Skipped, null },
        { PostmortemStatusTokens.Requested, LifecycleStepStatus.Current, LifecyclePhase.Waiting, LifecycleStepStatus.Upcoming, null },
        { PostmortemStatusTokens.Claimed, LifecycleStepStatus.Done, null, LifecycleStepStatus.Current, LifecyclePhase.Preparing },
        { PostmortemStatusTokens.Running, LifecycleStepStatus.Done, null, LifecycleStepStatus.Current, LifecyclePhase.Running },
        { PostmortemStatusTokens.Completed, LifecycleStepStatus.Done, null, LifecycleStepStatus.Done, null },
        { PostmortemStatusTokens.Failed, LifecycleStepStatus.Done, null, LifecycleStepStatus.Current, LifecyclePhase.Failed },
    };

    [Theory]
    [MemberData(nameof(Records))]
    public void WhenAFinishedIssueHasARecord_TheRecordedStatusDecidesBothSteps(
        string status,
        LifecycleStepStatus queuedStatus,
        LifecyclePhase? queuedPhase,
        LifecycleStepStatus postmortemStatus,
        LifecyclePhase? postmortemPhase)
    {
        // Arrange
        Issue issue = new IssueBuilder().Completed();

        // Act
        IReadOnlyList<LifecyclePathStep> path = For(issue, selfImprovementEnabled: true, RecordFor(issue, status));

        // Assert
        (Step(path, IssueLifecycleStep.PostmortemQueued), Step(path, IssueLifecycleStep.Postmortem))
            .ShouldBe(((queuedStatus, queuedPhase), (postmortemStatus, postmortemPhase)));
    }

    [Theory]
    [InlineData(PostmortemStatusTokens.Completed, LifecycleStepStatus.Done)]
    [InlineData(PostmortemStatusTokens.Running, LifecycleStepStatus.Current)]
    [InlineData(PostmortemStatusTokens.Skipped, LifecycleStepStatus.Skipped)]
    public void WhenSelfImprovementIsOffAndAFinishedIssueHasARecord_TheRecordWinsOverOff(
        string status,
        LifecycleStepStatus expected)
    {
        // Arrange
        Issue issue = new IssueBuilder().Completed();

        // Act
        IReadOnlyList<LifecyclePathStep> path = For(issue, selfImprovementEnabled: false, RecordFor(issue, status));

        // Assert
        path.Single(s => s.Step == IssueLifecycleStep.Postmortem).Status.ShouldBe(expected);
    }

    [Fact]
    public void WhenAPostmortemIsQueuedWhileSelfImprovementIsOff_TheQueueStepIsCurrent()
    {
        // Arrange
        Issue issue = new IssueBuilder().Completed();

        // Act
        IReadOnlyList<LifecyclePathStep> path = For(
            issue,
            selfImprovementEnabled: false,
            RecordFor(issue, PostmortemStatusTokens.Requested));

        // Assert
        PostmortemStatuses(path).ShouldBe((LifecycleStepStatus.Current, LifecycleStepStatus.Upcoming));
    }

    [Fact]
    public void WhenTheRecordFinishedBeforeTheIssueEnteredItsState_TheRecordIsIgnored()
    {
        // Arrange
        Issue issue = new IssueBuilder().Completed();
        PostmortemStatusInfo earlier = RecordFor(issue, PostmortemStatusTokens.Completed) with
        {
            FinishedAt = issue.EnteredStateAt.AddMinutes(-1),
        };

        // Act
        IReadOnlyList<LifecyclePathStep> path = For(issue, selfImprovementEnabled: false, earlier);

        // Assert
        PostmortemStatuses(path).ShouldBe((LifecycleStepStatus.Off, LifecycleStepStatus.Off));
    }

    [Fact]
    public void WhenAFinishedIssuesPostmortemRuns_TheIssuesDoneStepIsTheFirstCurrentEntry()
    {
        // Arrange
        Issue issue = new IssueBuilder().Completed();

        // Act
        IReadOnlyList<LifecyclePathStep> path = For(
            issue,
            selfImprovementEnabled: true,
            RecordFor(issue, PostmortemStatusTokens.Running));

        // Assert
        path.Where(s => s.Status == LifecycleStepStatus.Current).Select(s => s.Step)
            .ShouldBe([IssueLifecycleStep.Done, IssueLifecycleStep.Postmortem]);
    }

    [Fact]
    public void WhenATerminallyFailedIssuesPostmortemCompleted_DoneIsUpcomingAndPostmortemIsDone()
    {
        // Arrange
        Issue issue = new IssueBuilder().Failed();

        // Act
        IReadOnlyList<LifecyclePathStep> path = For(
            issue,
            selfImprovementEnabled: true,
            RecordFor(issue, PostmortemStatusTokens.Completed));

        // Assert
        (path.Single(s => s.Step == IssueLifecycleStep.Done).Status, PostmortemStatuses(path).Postmortem)
            .ShouldBe((LifecycleStepStatus.Upcoming, LifecycleStepStatus.Done));
    }

    private static IReadOnlyList<LifecyclePathStep> For(
        Issue issue,
        bool selfImprovementEnabled,
        PostmortemStatusInfo? record) =>
        IssueLifecyclePath.For(issue, runPhase: null, waitsToCatchUp: false, AllOn, selfImprovementEnabled, record);

    private static PostmortemStatusInfo RecordFor(Issue issue, string status) =>
        new(status, SkippedReason: null, FailureCategory: null, FinishedAt: issue.EnteredStateAt);

    private static (LifecycleStepStatus Queued, LifecycleStepStatus Postmortem) PostmortemStatuses(
        IReadOnlyList<LifecyclePathStep> path) =>
        (path.Single(s => s.Step == IssueLifecycleStep.PostmortemQueued).Status,
            path.Single(s => s.Step == IssueLifecycleStep.Postmortem).Status);

    private static (LifecycleStepStatus Status, LifecyclePhase? Phase) Step(
        IReadOnlyList<LifecyclePathStep> path,
        IssueLifecycleStep step)
    {
        LifecyclePathStep entry = path.Single(s => s.Step == step);
        return (entry.Status, entry.Phase);
    }
}
