using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.ReviewConflict;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.ReviewConflict.ReviewConflictQueueTests;

/// <summary>
/// The review conflict slot: oldest-first checks, one conflict fix per repository at a time, held until the holder
/// leaves the review cycle.
/// </summary>
public sealed class ReviewConflictQueueRules
{
    private const string DefaultHead = "d000000000000000000000000000000000000001";
    private const string MovedDefaultHead = "d000000000000000000000000000000000000002";

    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();
    private static readonly DateTimeOffset Entered = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static string Head(int number, int version = 1) => $"{number:D4}{version:D36}";

    private static ReviewIssueInfo Review(
        int number,
        int minutesAfterEntry = 0,
        string? verifiedHead = null,
        int conflictAttempts = 0) =>
        new(
            number,
            $"https://github.com/owner/repo/pull/{number}",
            Entered,
            verifiedHead ?? Head(number),
            ChecksPassed: true,
            IsPullRequestMarkedReady: true,
            BranchName: $"feat/{number}-thing",
            EnteredReviewAt: Entered.AddMinutes(minutesAfterEntry),
            RebaseConflictAttempts: conflictAttempts,
            RebaseConflictAttemptLimit: 2);

    private static ReviewConflictPair PairOf(ReviewIssueInfo issue, string defaultHead = DefaultHead) =>
        ReviewConflictPair.Of(issue.VerifiedHeadSha!, defaultHead);

    private static ReviewConflictQueue Empty() => ReviewConflictQueue.From(RepositoryId, []);

    private static RecordedCheck Conflict(
        ReviewConflictQueue queue,
        ReviewIssueInfo issue,
        string defaultHead = DefaultHead,
        IReadOnlyList<ReviewIssueInfo>? inReview = null) =>
        queue.Record(inReview ?? [issue], issue, PairOf(issue, defaultHead), ReviewConflictOutcome.Conflict, Now);

    [Fact]
    public void Record_OnePullRequestConflicting_TakesTheFreeSlot()
    {
        // Arrange
        ReviewConflictQueue queue = Empty();
        ReviewIssueInfo issue = Review(1);

        // Act
        RecordedCheck recorded = Conflict(queue, issue);

        // Assert
        recorded.ShouldSatisfyAllConditions(
            () => recorded.TookSlot.ShouldBeTrue(),
            () => recorded.IsNew.ShouldBeTrue(),
            () => recorded.Row.HoldsSlot.ShouldBeTrue(),
            () => recorded.Row.CheckedPullRequestHeadSha.ShouldBe(Head(1)),
            () => recorded.Row.CheckedDefaultHeadSha.ShouldBe(DefaultHead),
            () => recorded.Row.CheckedAt.ShouldBe(Now));
        queue.SlotHolder.ShouldBe(1);
    }

    [Fact]
    public void Record_TwoPullRequestsBothConflicting_TheSecondWaitsForTheFirst()
    {
        // Arrange
        ReviewConflictQueue queue = Empty();
        ReviewIssueInfo first = Review(1);
        ReviewIssueInfo second = Review(2, minutesAfterEntry: 5);
        Conflict(queue, first);

        // Act
        RecordedCheck recorded = Conflict(queue, second);

        // Assert
        recorded.ShouldSatisfyAllConditions(
            () => recorded.TookSlot.ShouldBeFalse(),
            () => recorded.Row.HoldsSlot.ShouldBeFalse(),
            () => recorded.Row.Outcome.ShouldBe(ReviewConflictOutcome.Conflict));
        queue.WaitsFor(2, Head(2)).ShouldBe(1);
        queue.WaitsFor(1, Head(1)).ShouldBeNull();
        queue.Advance([first, second], DefaultHead).ShouldBeOfType<ReviewConflictStep.Idle>();
    }

    [Fact]
    public void Forget_WhenTheHolderMerges_FreesTheSlotAndTheWaitingConflictTakesItWithoutANewCheck()
    {
        // Arrange
        ReviewConflictQueue queue = Empty();
        ReviewIssueInfo second = Review(2, minutesAfterEntry: 5);
        Conflict(queue, Review(1));
        Conflict(queue, second);

        // Act
        IReadOnlyList<ReviewConflictCheck> forgotten = queue.Forget(new HashSet<int> { 2 });
        ReviewConflictStep step = queue.Advance([second], DefaultHead);

        // Assert
        forgotten.ShouldHaveSingleItem().IssueNumber.ShouldBe(1);
        ReviewConflictStep.Fix fix = step.ShouldBeOfType<ReviewConflictStep.Fix>();
        fix.Issue.IssueNumber.ShouldBe(2);
        fix.Pair.ShouldBe(PairOf(second));
        queue.SlotHolder.ShouldBe(2);
    }

    [Fact]
    public void Forget_WhenTheHolderCloses_FreesTheSlotAndAWaitingPullRequestOnAMovedDefaultIsCheckedAgain()
    {
        // Arrange
        ReviewConflictQueue queue = Empty();
        ReviewIssueInfo second = Review(2, minutesAfterEntry: 5);
        Conflict(queue, Review(1));
        Conflict(queue, second);

        // Act
        queue.Forget(new HashSet<int> { 2 });
        ReviewConflictStep step = queue.Advance([second], MovedDefaultHead);

        // Assert
        queue.SlotHolder.ShouldBeNull();
        ReviewConflictStep.Check check = step.ShouldBeOfType<ReviewConflictStep.Check>();
        check.Pair.CheckKey.ShouldBe($"{Head(2)}:{MovedDefaultHead}");
    }

    [Fact]
    public void Record_WhenTheHolderIsBackInReviewUnmergedAndClean_KeepsTheSlot()
    {
        // Arrange
        ReviewConflictQueue queue = Empty();
        ReviewIssueInfo second = Review(2, minutesAfterEntry: 5);
        Conflict(queue, Review(1));
        Conflict(queue, second);
        ReviewIssueInfo fixedHolder = Review(1, verifiedHead: Head(1, version: 2), conflictAttempts: 1);

        // Act
        queue.Forget(new HashSet<int> { 1, 2 });
        RecordedCheck recorded = queue.Record([fixedHolder, second], fixedHolder, PairOf(fixedHolder), ReviewConflictOutcome.Clean, Now);

        // Assert
        recorded.Row.HoldsSlot.ShouldBeTrue();
        queue.SlotHolder.ShouldBe(1);
        queue.WaitsFor(2, Head(2)).ShouldBe(1);
        queue.Advance([fixedHolder, second], DefaultHead).ShouldBeOfType<ReviewConflictStep.Idle>();
    }

    [Fact]
    public void Advance_WhenAPersonSentAWaitingPullRequestToItsFix_ChecksItsNewHeadAndLeavesTheHolderTheSlot()
    {
        // Arrange
        ReviewConflictQueue queue = Empty();
        Conflict(queue, Review(1));
        Conflict(queue, Review(2, minutesAfterEntry: 5));
        ReviewIssueInfo revised = Review(2, minutesAfterEntry: 90, verifiedHead: Head(2, version: 2));

        // Act
        queue.Forget(new HashSet<int> { 1, 2 });
        ReviewConflictStep step = queue.Advance([Review(1), revised], DefaultHead);

        // Assert
        step.ShouldBeOfType<ReviewConflictStep.Check>().Issue.IssueNumber.ShouldBe(2);
        queue.WaitsFor(2, Head(2, version: 2)).ShouldBeNull();
        queue.SlotHolder.ShouldBe(1);
    }

    [Fact]
    public void Advance_ChecksTheUncheckedPullRequestsOldestFirstByReviewEntry()
    {
        // Arrange
        ReviewConflictQueue queue = Empty();
        ReviewIssueInfo newer = Review(1, minutesAfterEntry: 30);
        ReviewIssueInfo older = Review(2, minutesAfterEntry: 0);

        // Act
        ReviewConflictStep step = queue.Advance([newer, older], DefaultHead);

        // Assert
        ReviewConflictStep.Check check = step.ShouldBeOfType<ReviewConflictStep.Check>();
        check.Issue.IssueNumber.ShouldBe(2);
        check.Pair.CheckKey.ShouldBe($"{Head(2)}:{DefaultHead}");
    }

    [Fact]
    public void Advance_SkipsAnAlreadyCheckedPairAndAnIssueWithNoVerifiedHead()
    {
        // Arrange
        ReviewConflictQueue queue = Empty();
        ReviewIssueInfo checkedClean = Review(1);
        queue.Record([checkedClean], checkedClean, PairOf(checkedClean), ReviewConflictOutcome.Clean, Now);
        ReviewIssueInfo noHead = Review(2, minutesAfterEntry: 1) with { VerifiedHeadSha = null };
        ReviewIssueInfo notYetChecked = Review(3, minutesAfterEntry: 2);

        // Act
        ReviewConflictStep step = queue.Advance([checkedClean, noHead, notYetChecked], DefaultHead);

        // Assert
        step.ShouldBeOfType<ReviewConflictStep.Check>().Issue.IssueNumber.ShouldBe(3);
    }

    [Fact]
    public void Record_WhenTheConflictAttemptsAreAtTheCap_TheConflictWaitsWithoutTakingTheFreeSlot()
    {
        // Arrange
        ReviewConflictQueue queue = Empty();
        ReviewIssueInfo exhausted = Review(1, conflictAttempts: 2);

        // Act
        RecordedCheck recorded = Conflict(queue, exhausted);

        // Assert
        recorded.TookSlot.ShouldBeFalse();
        queue.SlotHolder.ShouldBeNull();
    }

    [Fact]
    public void Record_WhenTheCheckedHeadIsNotTheVerifiedHead_TheConflictWaitsWithoutTakingTheFreeSlot()
    {
        // Arrange
        ReviewConflictQueue queue = Empty();
        ReviewIssueInfo moved = Review(1, verifiedHead: Head(1, version: 2));

        // Act
        RecordedCheck recorded = queue.Record(
            [moved],
            moved,
            ReviewConflictPair.Of(Head(1), DefaultHead),
            ReviewConflictOutcome.Conflict,
            Now);

        // Assert
        recorded.TookSlot.ShouldBeFalse();
        queue.SlotHolder.ShouldBeNull();
    }

    [Fact]
    public void Record_WhenTheHolderConflictsAgainAfterItsFix_SendsItToAnotherFix()
    {
        // Arrange
        ReviewConflictQueue queue = Empty();
        Conflict(queue, Review(1));
        ReviewIssueInfo fixedHolder = Review(1, verifiedHead: Head(1, version: 2), conflictAttempts: 1);

        // Act
        RecordedCheck recorded = Conflict(queue, fixedHolder, MovedDefaultHead);

        // Assert
        recorded.ShouldSatisfyAllConditions(
            () => recorded.TookSlot.ShouldBeTrue(),
            () => recorded.IsNew.ShouldBeFalse());
    }

    [Fact]
    public void Record_WhenAnOlderWaitingConflictCanTakeTheFreeSlot_TheNewerConflictWaitsAndAdvanceSendsTheOlderFirst()
    {
        // Arrange
        ReviewConflictQueue queue = Empty();
        ReviewIssueInfo older = Review(2, minutesAfterEntry: 5);
        ReviewIssueInfo newer = Review(3, minutesAfterEntry: 10);
        Conflict(queue, Review(1));
        Conflict(queue, older, inReview: [Review(1), older]);
        queue.Forget(new HashSet<int> { 2, 3 });

        // Act
        RecordedCheck recorded = Conflict(queue, newer, inReview: [older, newer]);
        ReviewConflictStep step = queue.Advance([older, newer], DefaultHead);

        // Assert
        recorded.TookSlot.ShouldBeFalse();
        step.ShouldBeOfType<ReviewConflictStep.Fix>().Issue.IssueNumber.ShouldBe(2);
        queue.WaitsFor(3, Head(3)).ShouldBe(2);
    }

    [Fact]
    public void Record_WhenTheOlderWaitingConflictIsAtTheCap_TheNewerConflictTakesTheFreeSlot()
    {
        // Arrange
        ReviewConflictQueue queue = Empty();
        ReviewIssueInfo older = Review(2, minutesAfterEntry: 5, conflictAttempts: 2);
        ReviewIssueInfo newer = Review(3, minutesAfterEntry: 10);
        Conflict(queue, older, inReview: [older]);

        // Act
        RecordedCheck recorded = Conflict(queue, newer, inReview: [older, newer]);

        // Assert
        recorded.TookSlot.ShouldBeTrue();
        queue.SlotHolder.ShouldBe(3);
    }
}
