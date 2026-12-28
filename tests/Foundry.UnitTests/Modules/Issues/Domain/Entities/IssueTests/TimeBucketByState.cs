using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.IssueTests;

/// <summary>
/// Every state type declares the time bucket its time counts toward. A state type with no row here fails
/// <see cref="WhenEveryStateTypeIsListed_EachHasAnExpectedBucket"/>.
/// </summary>
public sealed class TimeBucketByState
{
    private static readonly IReadOnlyList<(string State, Func<Issue> Build, TimeBucket Bucket)> Rows =
    [
        ("detected", () => new IssueBuilder().Detected(), TimeBucket.FoundryCode),
        ("triage_queued", () => new IssueBuilder().TriageQueued(), TimeBucket.Waiting),
        ("triage_blocked", () => new IssueBuilder().TriageBlocked([2]), TimeBucket.Waiting),
        ("triage_in_progress", () => new IssueBuilder().TriageInProgress(), TimeBucket.ClaudeWorking),
        ("triage_failed", () => new IssueBuilder().WithFailureCategory(FailureCategory.TimedOut).TriageFailed(), TimeBucket.You),
        ("queued", () => new IssueBuilder().FreshQueued(), TimeBucket.Waiting),
        ("blocked", () => new IssueBuilder().WithBlockedBy([2]).TriageFailed().SkipTriage(DateTimeOffset.UtcNow), TimeBucket.Waiting),
        ("revision_queued (feedback)", () => new IssueBuilder().RevisionQueued(), TimeBucket.Waiting),
        ("revision_queued (findings)", () => new IssueBuilder().RevisionQueuedFromReviewFindings(), TimeBucket.Waiting),
        ("revision_queued (checks)", () => new IssueBuilder().ChecksPending().FixChecks([new FailingCheck("ci/build", "failure", null)], DateTimeOffset.UtcNow), TimeBucket.Waiting),
        ("continuation_queued", () => new IssueBuilder().ContinuableFailed().Retry(DateTimeOffset.UtcNow), TimeBucket.Waiting),
        ("revision_blocked", () => new IssueBuilder().RevisionBlocked([2]), TimeBucket.Waiting),
        ("continuation_blocked", () => new IssueBuilder().ContinuationBlocked([2]), TimeBucket.Waiting),
        ("in_progress", () => new IssueBuilder().InProgress(), TimeBucket.ClaudeWorking),
        ("revision_in_progress", () => new IssueBuilder().RevisionInProgress(), TimeBucket.ClaudeWorking),
        ("rebase_pending (after run)", () => new IssueBuilder().RebasePending(), TimeBucket.FoundryCode),
        ("rebase_pending (catch up)", () => new IssueBuilder().RebasePendingForCatchUp(), TimeBucket.FoundryCode),
        ("checks_pending (after run)", () => new IssueBuilder().ChecksPending(), TimeBucket.FoundryCode),
        ("checks_pending (catch up)", () => new IssueBuilder().RebasePendingForCatchUp().MarkChecksPending(new RebaseOutcome.UpToDate(), DateTimeOffset.UtcNow), TimeBucket.FoundryCode),
        ("merge_pending", () => new IssueBuilder().MergePending(), TimeBucket.FoundryCode),
        ("mark_ready_pending", () => new IssueBuilder().MarkReadyPending(), TimeBucket.FoundryCode),
        ("failed", () => new IssueBuilder().WithFailureCategory(FailureCategory.TimedOut).Failed(), TimeBucket.You),
        ("continuable_failed", () => new IssueBuilder().WithFailureCategory(FailureCategory.UsageLimited).ContinuableFailed(), TimeBucket.You),
        ("revision_failed", () => new IssueBuilder().WithFailureCategory(FailureCategory.TurnLimit).RevisionFailed(), TimeBucket.You),
        ("unchanged", () => new IssueBuilder().Unchanged(), TimeBucket.You),
        ("publish_failed (implement)", () => new IssueBuilder().PublishFailed(), TimeBucket.You),
        ("publish_failed (revision)", () => new IssueBuilder().PublishFailedFromRevision(), TimeBucket.You),
        ("publish_blocked (implement)", () => new IssueBuilder().PublishBlocked(), TimeBucket.You),
        ("publish_blocked (revision)", () => new IssueBuilder().PublishBlockedFromRevision(), TimeBucket.You),
        ("branch_diverged (moved)", () => new IssueBuilder().BranchDiverged(), TimeBucket.You),
        ("branch_diverged (protected)", () => new IssueBuilder().BranchDiverged(reason: BranchDivergenceReason.ForcePushProtected), TimeBucket.You),
        ("review_queued", () => new IssueBuilder().WithChecksOutcome(new ChecksOutcome.NoneDetected()).ReviewQueued(), TimeBucket.Waiting),
        ("review_in_progress", () => new IssueBuilder().ReviewInProgress(), TimeBucket.ClaudeWorking),
        ("review_failed", () => new IssueBuilder().ReviewFailed(), TimeBucket.You),
        ("awaiting_input", () => new IssueBuilder().AwaitingInput(), TimeBucket.You),
        ("review (checks)", () => new IssueBuilder().WithChecksOutcome(new ChecksOutcome.Unfinished()).Review(), TimeBucket.You),
        ("review (review skipped)", () => new IssueBuilder().ReviewSkipped(), TimeBucket.You),
        ("completed", () => new IssueBuilder().Completed(), TimeBucket.FoundryCode),
    ];

    public static TheoryData<string, TimeBucket> Expected => new(Rows.Select(r => (r.State, r.Bucket)));

    [Theory]
    [MemberData(nameof(Expected))]
    public void WhenStateIsEntered_ItsTimeBucketIsTheTablesBucket(string state, TimeBucket bucket)
    {
        // Arrange
        Func<Issue> build = Rows.Single(r => r.State == state).Build;

        // Act
        Issue issue = build();

        // Assert
        issue.TimeBucket.ShouldBe(bucket);
    }

    [Fact]
    public void WhenEveryStateTypeIsListed_EachHasAnExpectedBucket()
    {
        // Arrange
        IReadOnlyList<Type> stateTypes = typeof(Issue).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Issue)) && !t.IsAbstract)
            .ToList();

        // Act
        IReadOnlyList<Type> covered = Rows.Select(r => r.Build().GetType()).Distinct().ToList();

        // Assert
        stateTypes.Except(covered).ShouldBeEmpty();
    }
}
