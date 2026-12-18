using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Shared;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.States.ReviewIssueTests;

public sealed class FixChecks
{
    private const string VerifiedHead = "0123456789abcdef0123456789abcdef01234567";

    private static readonly FailingCheck ScriptFailure = new("build", "failure", "https://ci.example/build");

    private static readonly FailingCheck InfrastructureFailure =
        new("deploy", "ci_quota_exceeded", "https://ci.example/deploy", IsInfrastructureFailure: true);

    [Fact]
    public void WhenTheChecksStillFail_QueuesAChecksFixForTheFixableChecksOnTheVerifiedHead()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder()
            .WithChecksOutcome(new ChecksOutcome.StillFailing([ScriptFailure, InfrastructureFailure]))
            .WithVerifiedHeadSha(VerifiedHead)
            .Review();
        DateTimeOffset fixedAt = DateTimeOffset.UtcNow;

        // Act
        RevisionQueuedIssue? queued = review.FixChecks(fixedAt);

        // Assert
        queued.ShouldNotBeNull().ShouldSatisfyAllConditions(
            q => q.Id.ShouldBe(review.Id),
            q => q.BranchName.ShouldBe(review.BranchName),
            q => q.PullRequestUrl.ShouldBe(review.PullRequestUrl),
            q => q.EnteredStateAt.ShouldBe(fixedAt),
            q => q.PriorFeedbackCutoffAt.ShouldBe(review.FeedbackCutoffAt),
            q => q.RebaseConflictAttempts.ShouldBe(review.RebaseConflictAttempts),
            q => q.Trigger.ShouldBeOfType<RevisionTrigger.FailedChecks>().ShouldSatisfyAllConditions(
                t => t.FailingChecks.ShouldHaveSingleItem().ShouldBe(ScriptFailure),
                t => t.HeadSha.ShouldBe(VerifiedHead)),
            q => review.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<IssueRevisionQueued>());
    }

    [Fact]
    public void WhenTheFixBudgetWasSpent_StartsAFreshBudgetWithThisRunCounted()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder()
            .WithFailingChecks([ScriptFailure])
            .ChecksPendingAtCap()
            .ToReviewMarkedReady(new ChecksOutcome.StillFailing([ScriptFailure]), VerifiedHead, DateTimeOffset.UtcNow);

        // Act
        RevisionQueuedIssue? queued = review.FixChecks(DateTimeOffset.UtcNow);

        // Assert
        queued.ShouldNotBeNull().ChecksFixAttempts.ShouldBe(1);
    }

    [Fact]
    public void WhenTheVerifiedHeadIsUnknown_QueuesTheFixWithoutAHead()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder()
            .WithChecksOutcome(new ChecksOutcome.StillFailing([ScriptFailure]))
            .WithVerifiedHeadSha(null)
            .Review();

        // Act
        RevisionQueuedIssue? queued = review.FixChecks(DateTimeOffset.UtcNow);

        // Assert
        queued.ShouldNotBeNull().Trigger.ShouldBeOfType<RevisionTrigger.FailedChecks>().HeadSha.ShouldBeNull();
    }

    [Fact]
    public void WhenEveryFailingCheckIsAnInfrastructureFailure_ReturnsNull()
    {
        // Arrange
        ReviewIssue review = new IssueBuilder()
            .WithChecksOutcome(new ChecksOutcome.StillFailing([InfrastructureFailure]))
            .WithVerifiedHeadSha(VerifiedHead)
            .Review();

        // Act
        RevisionQueuedIssue? queued = review.FixChecks(DateTimeOffset.UtcNow);

        // Assert
        queued.ShouldSatisfyAllConditions(
            () => queued.ShouldBeNull(),
            () => review.DomainEvents.ShouldBeEmpty());
    }

    public static TheoryData<ChecksOutcome> OutcomesWithNothingToFix() =>
    [
        new ChecksOutcome.Passed(),
        new ChecksOutcome.NoneDetected(),
        new ChecksOutcome.Unfinished(),
        new ChecksOutcome.InfrastructureFailed([InfrastructureFailure]),
        new ChecksOutcome.Unreadable(),
    ];

    [Theory]
    [MemberData(nameof(OutcomesWithNothingToFix))]
    public void WhenTheChecksDidNotStillFail_ReturnsNull(ChecksOutcome outcome)
    {
        // Arrange
        ReviewIssue review = new IssueBuilder()
            .WithChecksOutcome(outcome)
            .WithVerifiedHeadSha(VerifiedHead)
            .Review();

        // Act
        RevisionQueuedIssue? queued = review.FixChecks(DateTimeOffset.UtcNow);

        // Assert
        queued.ShouldSatisfyAllConditions(
            () => queued.ShouldBeNull(),
            () => review.DomainEvents.ShouldBeEmpty());
    }
}
