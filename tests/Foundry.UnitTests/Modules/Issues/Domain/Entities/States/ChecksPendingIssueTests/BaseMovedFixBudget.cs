using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.States.ChecksPendingIssueTests;

/// <summary>
/// An after-run rebase that moves the branch onto new default-branch commits gives an exhausted checks fix budget one
/// fresh start per issue, which a person-sourced reset re-arms.
/// </summary>
public sealed class BaseMovedFixBudget
{
    private const string Head = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static readonly IReadOnlyList<FailingCheck> Failing =
    [
        new FailingCheck("ci/build", "failure", "https://github.com/owner/repo/actions/runs/1"),
    ];

    public static TheoryData<RebaseOutcome> NotRebasedOutcomes() =>
    [
        new RebaseOutcome.UpToDate(),
        new RebaseOutcome.Disabled(),
        new RebaseOutcome.Skipped("provider-error"),
        new RebaseOutcome.Conflict(),
    ];

    [Fact]
    public void WhenAnExhaustedAfterRunRebaseMovesTheBase_GrantsAFreshFixBudget()
    {
        // Arrange
        RebasePendingIssue rebasePending = UnchangedFixRun().MarkUnchangedRebasePending(Now, Now);
        rebasePending.ChecksFixAttempts.ShouldBe(ChecksPendingIssue.ChecksMaxFixPushes);

        // Act
        ChecksPendingIssue checksPending = rebasePending.MarkChecksPending(new RebaseOutcome.Rebased(), Now);

        // Assert
        checksPending.ShouldSatisfyAllConditions(
            () => checksPending.ChecksFixAttempts.ShouldBe(0),
            () => checksPending.BaseMovedFixBudgetGranted.ShouldBeTrue());
    }

    [Fact]
    public void WhenTheFixBudgetWasSpentByPushesAndTheBaseMoves_GrantsAFreshFixBudget()
    {
        // Arrange
        RebasePendingIssue rebasePending = new IssueBuilder()
            .WithFailingChecks(Failing)
            .ChecksPendingFromFixChecks()
            .FixChecks(Failing, Now)
            .Claim(WorkerRunId.New(), Now)
            .MarkRebasePending(Now, Now);
        rebasePending.ChecksFixAttempts.ShouldBe(ChecksPendingIssue.ChecksMaxFixPushes);

        // Act
        ChecksPendingIssue checksPending = rebasePending.MarkChecksPending(new RebaseOutcome.Rebased(), Now);

        // Assert
        checksPending.ChecksFixAttempts.ShouldBe(0);
    }

    [Fact]
    public void WhenTheGrantIsSpentAndTheBaseMovesAgain_CarriesTheExhaustedFixBudget()
    {
        // Arrange
        RebasePendingIssue rebasePending = SpendGrantedBudget();

        // Act
        ChecksPendingIssue checksPending = rebasePending.MarkChecksPending(new RebaseOutcome.Rebased(), Now);

        // Assert
        checksPending.ShouldSatisfyAllConditions(
            () => checksPending.ChecksFixAttempts.ShouldBe(ChecksPendingIssue.ChecksMaxFixPushes),
            () => checksPending.BaseMovedFixBudgetGranted.ShouldBeTrue());
    }

    [Fact]
    public void WhenTheGrantIsSpentAndTheBaseMovesAgain_ARedVerdictGoesToReview()
    {
        // Arrange
        ChecksPendingIssue checksPending = SpendGrantedBudget().MarkChecksPending(new RebaseOutcome.Rebased(), Now);
        ChecksOutcome.StillFailing stillFailing = new(Failing);

        checksPending.RecordPullRequestMarkedReady(checksPending.PullRequestUrl);

        // Act
        Issue next = checksPending.ResolveVerdict(stillFailing, autoMerge: true, reviewPullRequests: false, Head, Now);

        // Assert
        next.ShouldBeOfType<ReviewIssue>().ChecksOutcome.ShouldBe(stillFailing);
    }

    [Theory]
    [MemberData(nameof(NotRebasedOutcomes))]
    public void WhenAnExhaustedAfterRunRebaseDoesNotMoveTheBranch_CarriesTheExhaustedFixBudget(RebaseOutcome outcome)
    {
        // Arrange
        RebasePendingIssue rebasePending = UnchangedFixRun().MarkUnchangedRebasePending(Now, Now);

        // Act
        ChecksPendingIssue checksPending = rebasePending.MarkChecksPending(outcome, Now);

        // Assert
        checksPending.ShouldSatisfyAllConditions(
            () => checksPending.ChecksFixAttempts.ShouldBe(ChecksPendingIssue.ChecksMaxFixPushes),
            () => checksPending.BaseMovedFixBudgetGranted.ShouldBeFalse());
    }

    [Theory]
    [MemberData(nameof(NotRebasedOutcomes))]
    public void WhenAGrantedIssuesAfterRunRebaseDoesNotMoveTheBranch_KeepsTheGrant(RebaseOutcome outcome)
    {
        // Arrange
        RebasePendingIssue rebasePending = SpendGrantedBudget();

        // Act
        ChecksPendingIssue checksPending = rebasePending.MarkChecksPending(outcome, Now);

        // Assert
        checksPending.ShouldSatisfyAllConditions(
            () => checksPending.ChecksFixAttempts.ShouldBe(ChecksPendingIssue.ChecksMaxFixPushes),
            () => checksPending.BaseMovedFixBudgetGranted.ShouldBeTrue());
    }

    [Fact]
    public void WhenBudgetRemainsAndTheBaseMoves_CarriesTheFixAttemptsWithoutSpendingTheGrant()
    {
        // Arrange
        RebasePendingIssue rebasePending = UnchangedFixRun().MarkRebasePending(Now, Now);
        rebasePending.ChecksFixAttempts.ShouldBe(1);

        // Act
        ChecksPendingIssue checksPending = rebasePending.MarkChecksPending(new RebaseOutcome.Rebased(), Now);

        // Assert
        checksPending.ShouldSatisfyAllConditions(
            () => checksPending.ChecksFixAttempts.ShouldBe(1),
            () => checksPending.BaseMovedFixBudgetGranted.ShouldBeFalse());
    }

    [Fact]
    public void WhenABeforeReadyRebaseMovesTheBaseOnAnExhaustedBudget_CarriesTheFixAttempts()
    {
        // Arrange
        RebasePendingIssue beforeReady = (RebasePendingIssue)new IssueBuilder()
            .WithFailingChecks(Failing)
            .ChecksPendingAtCap()
            .ResolveVerdict(new ChecksOutcome.Passed(), autoMerge: false, reviewPullRequests: false, Head, Now);
        beforeReady.Reason.ShouldBeOfType<RebasePendingReason.BeforeReady>();
        beforeReady.ChecksFixAttempts.ShouldBe(ChecksPendingIssue.ChecksMaxFixPushes);

        // Act
        ChecksPendingIssue checksPending = beforeReady.MarkChecksPending(new RebaseOutcome.Rebased(), Now);

        // Assert
        checksPending.ShouldSatisfyAllConditions(
            () => checksPending.ChecksFixAttempts.ShouldBe(ChecksPendingIssue.ChecksMaxFixPushes),
            () => checksPending.BaseMovedFixBudgetGranted.ShouldBeFalse());
    }

    [Fact]
    public void WhenACatchUpRebaseMovesTheBase_TheCatchUpResetsTheBudgetWithoutAGrant()
    {
        // Arrange
        RebasePendingIssue catchUp = ((MergePendingIssue)new IssueBuilder()
                .WithFailingChecks(Failing)
                .ChecksPendingAtCap()
                .ResolveVerdict(new ChecksOutcome.Passed(), autoMerge: true, reviewPullRequests: false, Head, Now))
            .CatchUp(Now);

        // Act
        ChecksPendingIssue checksPending = catchUp.MarkChecksPending(new RebaseOutcome.Rebased(), Now);

        // Assert
        checksPending.ShouldSatisfyAllConditions(
            () => checksPending.ChecksFixAttempts.ShouldBe(0),
            () => checksPending.BaseMovedFixBudgetGranted.ShouldBeFalse());
    }

    [Fact]
    public void WhenAPersonsPushResetsTheBudget_TheGrantIsReArmed()
    {
        // Arrange
        ReviewIssue review = SpendGrantedBudget()
            .MarkChecksPending(new RebaseOutcome.Rebased(), Now)
            .ToReviewMarkedReady(new ChecksOutcome.StillFailing(Failing), Head, Now);
        review.BaseMovedFixBudgetGranted.ShouldBeTrue();

        // Act
        ChecksPendingIssue checksPending = review.RecheckAfterHeadMoved(Now);

        // Assert
        checksPending.ShouldSatisfyAllConditions(
            () => checksPending.ChecksFixAttempts.ShouldBe(0),
            () => checksPending.BaseMovedFixBudgetGranted.ShouldBeFalse());
    }

    [Fact]
    public void WhenAMergePendingCatchUpResetsTheBudget_TheGrantIsReArmed()
    {
        // Arrange
        MergePendingIssue mergePending = (MergePendingIssue)GrantedChecksPending()
            .ResolveVerdict(new ChecksOutcome.Passed(), autoMerge: true, reviewPullRequests: false, Head, Now);
        mergePending.BaseMovedFixBudgetGranted.ShouldBeTrue();

        // Act
        RebasePendingIssue catchUp = mergePending.CatchUp(Now);

        // Assert
        catchUp.BaseMovedFixBudgetGranted.ShouldBeFalse();
    }

    private static RevisionInProgressIssue UnchangedFixRun()
    {
        RevisionInProgressIssue fixRun = new IssueBuilder()
            .WithFailingChecks(Failing)
            .ChecksPending()
            .FixChecks(Failing, Now)
            .Claim(WorkerRunId.New(), Now);
        fixRun.Trigger.ShouldBeOfType<RevisionTrigger.FailedChecks>();
        return fixRun;
    }

    private static ChecksPendingIssue GrantedChecksPending()
    {
        ChecksPendingIssue granted = UnchangedFixRun()
            .MarkUnchangedRebasePending(Now, Now)
            .MarkChecksPending(new RebaseOutcome.Rebased(), Now);
        granted.BaseMovedFixBudgetGranted.ShouldBeTrue();
        return granted;
    }

    /// <summary>The granted budget's fix runs both push: the issue waits on its after-run rebase, budget spent.</summary>
    private static RebasePendingIssue SpendGrantedBudget()
    {
        ChecksPendingIssue checksPending = GrantedChecksPending();
        for (int i = 0; i < ChecksPendingIssue.ChecksMaxFixPushes - 1; i++)
        {
            checksPending = ((RevisionQueuedIssue)checksPending
                    .ResolveVerdict(new ChecksOutcome.StillFailing(Failing), autoMerge: true, reviewPullRequests: false, Head, Now))
                .Claim(WorkerRunId.New(), Now)
                .MarkRebasePending(Now, Now)
                .MarkChecksPending(new RebaseOutcome.UpToDate(), Now);
        }

        RebasePendingIssue rebasePending = ((RevisionQueuedIssue)checksPending
                .ResolveVerdict(new ChecksOutcome.StillFailing(Failing), autoMerge: true, reviewPullRequests: false, Head, Now))
            .Claim(WorkerRunId.New(), Now)
            .MarkRebasePending(Now, Now);
        rebasePending.ChecksFixAttempts.ShouldBe(ChecksPendingIssue.ChecksMaxFixPushes);
        return rebasePending;
    }
}
