using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.Reviews;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Reviews.ReviewVerdictCommentTests;

public sealed class ComposeWithFoundryChecks
{
    private const string ReviewedCommit = "0123456789abcdef0123456789abcdef01234567";
    private const string ChecksLine = "Checks run by Foundry: passed on `0123456`.";

    private static RecordedReviewVerdict Verdict(IReadOnlyList<ReviewFinding>? findings = null) =>
        new(
            "Adds retry to webhook delivery.",
            findings ?? [],
            [],
            [],
            new ReviewTests(ReviewTestsAssessment.Adequate, "RetryTests covers the new path.", []),
            ReviewVerdictOutcome.Approved,
            ReviewedCommit,
            PatchId: null);

    [Fact]
    public void WhenFoundryChecksPassedOnTheReviewedCommit_TheLineStandsJustBeforeTheReviewedFooter()
    {
        // Act
        string comment = ReviewVerdictComment.Compose(Verdict(), [], null, ReviewedCommit);

        // Assert
        comment.ShouldEndWith($"\n{ChecksLine}\n\n_Reviewed `0123456`._");
    }

    [Fact]
    public void WithoutAFoundryChecksPass_TheCommentIsTheSameAsBefore()
    {
        // Act
        string comment = ReviewVerdictComment.Compose(Verdict(), [], null, null);

        // Assert
        comment.ShouldBe(ReviewVerdictComment.Compose(Verdict(), [], null));
        comment.ShouldNotContain("Checks run by Foundry");
    }

    [Fact]
    public void AnOversizedComment_KeepsTheLine()
    {
        // Arrange
        string longPath = new('b', 3_000);
        ReviewFinding[] blocking =
        [
            .. Enumerable.Range(1, 30).Select(i =>
                new ReviewFinding(longPath, 12, ReviewSeverity.Blocking, ReviewCategory.Correctness, null, $"blocking {i}")),
        ];

        // Act
        string comment = ReviewVerdictComment.Compose(Verdict(blocking), [], null, ReviewedCommit);

        // Assert
        comment.ShouldSatisfyAllConditions(
            () => comment.Length.ShouldBeLessThanOrEqualTo(60_000),
            () => comment.ShouldNotContain("blocking 30 "),
            () => comment.ShouldContain(ChecksLine));
    }

    [Fact]
    public void ACarriedApproval_AddsTheLineAfterItsNote()
    {
        // Arrange
        RecordedReviewVerdict carried = Verdict().CarryTo("fedcba9876543210fedcba9876543210fedcba98", WorkerRunId.New());

        // Act
        string comment = ReviewVerdictComment.Compose(carried, [], null, "fedcba9876543210fedcba9876543210fedcba98");

        // Assert
        comment.ShouldBe(
            "Approval carried to `fedcba9`: the change is unchanged since the review of `0123456`.\n\n"
            + "Checks run by Foundry: passed on `fedcba9`.");
    }
}
