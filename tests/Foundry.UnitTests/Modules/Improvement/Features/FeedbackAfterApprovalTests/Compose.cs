using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Packet.FeedbackAfterApproval;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.FeedbackAfterApprovalTests;

public sealed class Compose
{
    private static readonly DateTimeOffset Ten = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WindowEnd = Ten.AddHours(6);
    private static readonly string[] Keys = ["approved", "approved_for_person", "all"];

    private readonly IssueId _issueId = IssueId.New();
    private readonly List<ReviewApproval> _approvals = [];
    private readonly List<PersonReviewStay> _stays = [];
    private readonly List<DateTimeOffset> _feedback = [];

    [Fact]
    public void AnApprovalFollowedByPersonFeedbackIsInTheNumerator()
    {
        // Arrange
        ReviewApproval approval = Approval(Ten);
        Review(Ten.AddMinutes(10), Ten.AddMinutes(20));
        _feedback.Add(Ten.AddMinutes(20));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry approved = Entry(entries, "approved");
        approved.ShouldSatisfyAllConditions(
            () => (approved.Value, approved.Denominator).ShouldBe((1m, 1m)),
            () => approved.RunIds.ShouldBe([approval.RunId.Value]),
            () => (Entry(entries, "all").Value, Entry(entries, "all").Denominator).ShouldBe((1m, 1m)));
    }

    [Fact]
    public void AnApprovalWhosePersonReviewEndedWithoutFeedbackIsInTheDenominatorOnly()
    {
        // Arrange
        Approval(Ten);
        Review(Ten.AddMinutes(10), Ten.AddMinutes(20));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry approved = Entry(entries, "approved");
        (approved.Value, approved.Denominator, approved.RunIds.Count).ShouldBe((0m, 1m, 0));
    }

    [Fact]
    public void ApprovalsForAPersonAreTheirOwnEntryAndPartOfAll()
    {
        // Arrange
        Approval(Ten, ReviewVerdictOutcome.ApprovedForPerson);
        Review(Ten.AddMinutes(10), Ten.AddMinutes(20));
        _feedback.Add(Ten.AddMinutes(20));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        Keys
            .Select(key => (Entry(entries, key).Value, Entry(entries, key).Denominator))
            .ShouldBe([(0m, 0m), (1m, 1m), (1m, 1m)]);
    }

    [Fact]
    public void WhenEveryApprovalAutoMergesTheEntriesHaveNoData()
    {
        // Arrange
        Approval(Ten);
        Approval(Ten.AddHours(1), ReviewVerdictOutcome.ApprovedForPerson);

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        entries.Select(e => (e.Denominator, e.NoData)).ShouldAllBe(e => e.Denominator == 0m && e.NoData);
    }

    [Fact]
    public void APersonReviewStillOpenAtTheWindowsEndIsUnknownNotClean()
    {
        // Arrange
        Approval(Ten);
        Review(Ten.AddMinutes(10), WindowEnd);
        _feedback.Add(WindowEnd);

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry approved = Entry(entries, "approved");
        (approved.Value, approved.Denominator, approved.UnknownCount).ShouldBe((0m, 0m, 1));
    }

    [Fact]
    public void EachFeedbackLinksToItsOwnApprovalAndEachApprovalCountsOnce()
    {
        // Arrange
        ReviewApproval first = Approval(Ten, nextReviewAt: Ten.AddHours(1));
        Review(Ten.AddMinutes(10), Ten.AddMinutes(20));
        _feedback.Add(Ten.AddMinutes(20));
        ReviewApproval second = Approval(Ten.AddHours(1));
        Review(Ten.AddMinutes(70), Ten.AddMinutes(80));
        _feedback.Add(Ten.AddMinutes(80));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry approved = Entry(entries, "approved");
        (approved.Value, approved.Denominator).ShouldBe((2m, 2m));
        approved.RunIds.ShouldBe([second.RunId.Value, first.RunId.Value]);
    }

    [Fact]
    public void FeedbackAfterTheNextReviewIsNotTheApprovalsFeedback()
    {
        // Arrange
        Approval(Ten, nextReviewAt: Ten.AddMinutes(30));
        Review(Ten.AddMinutes(10), Ten.AddMinutes(15));
        _feedback.Add(Ten.AddMinutes(50));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry approved = Entry(entries, "approved");
        (approved.Value, approved.Denominator).ShouldBe((0m, 1m));
    }

    [Fact]
    public void APersonReviewAfterTheNextReviewIsNotTheApprovalsReview()
    {
        // Arrange
        Approval(Ten, nextReviewAt: Ten.AddMinutes(30));
        Review(Ten.AddMinutes(40), Ten.AddMinutes(50));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        Entry(entries, "approved").Denominator.ShouldBe(0m);
    }

    [Fact]
    public void SeveralPersonReviewStaysCountTheApprovalOnce()
    {
        // Arrange
        Approval(Ten);
        Review(Ten.AddMinutes(10), Ten.AddMinutes(15));
        Review(Ten.AddMinutes(25), Ten.AddMinutes(40));
        _feedback.Add(Ten.AddMinutes(40));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry approved = Entry(entries, "approved");
        (approved.Value, approved.Denominator).ShouldBe((1m, 1m));
    }

    [Fact]
    public void ALaterPersonReviewStillOpenAtTheWindowsEndLeavesTheApprovalUnknown()
    {
        // Arrange
        Approval(Ten);
        Review(Ten.AddMinutes(10), Ten.AddMinutes(15));
        Review(Ten.AddMinutes(25), null);

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry approved = Entry(entries, "approved");
        (approved.Denominator, approved.UnknownCount).ShouldBe((0m, 1));
    }

    [Fact]
    public void AnApprovalOfAnIssueWithNoLogHasNoPersonReview()
    {
        // Arrange
        _approvals.Add(new ReviewApproval(Guid.NewGuid(), WorkerRunId.New(), Ten, ReviewVerdictOutcome.Approved, null));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        (Entry(entries, "approved").Denominator, Entry(entries, "approved").UnknownCount).ShouldBe((0m, 0));
    }

    [Fact]
    public void EveryEntryIsLowerIsBetterAndItsDefinitionNamesWhatAZeroCanMean()
    {
        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        entries.Select(e => e.Id.Value).ShouldBe(
        [
            "improvement.feedback_after_approval.approved",
            "improvement.feedback_after_approval.approved_for_person",
            "improvement.feedback_after_approval.all",
        ]);
        entries.ShouldAllBe(e => e.Direction == MetricDirection.LowerIsBetter);
        string definition = Entry(entries, "all").Definition;
        definition.ShouldStartWith("(22) ");
        definition.ShouldContain("approvals that reached person review");
        definition.ShouldContain("the reviewer was right");
        definition.ShouldContain("merged without comment");
        definition.ShouldContain("the feedback went elsewhere");
    }

    [Fact]
    public void TheFamilyIsAGroupedFamilyWithATotal()
    {
        // Act & Assert
        ImprovementMetricIds.GroupedFamilies.ShouldContain(
            new SourceFamily("improvement.feedback_after_approval", 22, HasTotal: true));
    }

    private IReadOnlyList<MetricEntry> Run() =>
        FeedbackAfterApprovalComposer.Compose(WindowEnd, _approvals, [new PersonReviewHistory(_issueId, _stays, _feedback)]);

    private ReviewApproval Approval(
        DateTimeOffset completedAt,
        ReviewVerdictOutcome outcome = ReviewVerdictOutcome.Approved,
        DateTimeOffset? nextReviewAt = null)
    {
        ReviewApproval approval = new(_issueId.Value, WorkerRunId.New(), completedAt, outcome, nextReviewAt);
        _approvals.Add(approval);
        return approval;
    }

    private void Review(DateTimeOffset enteredAt, DateTimeOffset? leftAt) => _stays.Add(new PersonReviewStay(enteredAt, leftAt));

    private static MetricEntry Entry(IReadOnlyList<MetricEntry> entries, string key) =>
        entries.Single(e => e.Id.Value == $"improvement.feedback_after_approval.{key}");
}
