using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Infrastructure.Configurations;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Infrastructure.ReviewValueConvertersTests;

public sealed class Verdict
{
    private static RecordedReviewVerdict Recorded(IReadOnlyList<ReviewVerdictAdjustment>? adjustments) =>
        new(
            "Adds the thing.",
            [],
            [],
            [new ReviewCriterionAnswer("AC1", ReviewCriterionStatus.Met, "See tests.")],
            new ReviewTests(ReviewTestsAssessment.Adequate, "Covered.", ["tests/a_test.go"]),
            ReviewVerdictOutcome.ApprovedForPerson,
            "0123456789abcdef0123456789abcdef01234567",
            PatchId: null,
            Adjustments: adjustments);

    [Fact]
    public void WhenStoredAndRead_KeepsTheAdjustments()
    {
        // Arrange
        RecordedReviewVerdict verdict = Recorded([new ReviewVerdictAdjustment("Dropped a path.")]);

        // Act
        RecordedReviewVerdict? read = ReviewValueConverters.VerdictConverter.ConvertFromProvider(
            ReviewValueConverters.VerdictConverter.ConvertToProvider(verdict)) as RecordedReviewVerdict;

        // Assert
        read.ShouldNotBeNull().ShouldSatisfyAllConditions(
            () => read.Adjustments.ShouldBe([new ReviewVerdictAdjustment("Dropped a path.")]),
            () => read.ShouldBe(verdict));
    }

    [Fact]
    public void WhenStoredBeforeAdjustmentsWereRecorded_ReadsNoAdjustments()
    {
        // Arrange
        const string stored = """
            {"summary":"Adds the thing.","findings":[],"dimensions":[],"criteria":[],"tests":{"assessment":"adequate","reason":"Covered.","coveringTests":[]},"outcome":"approved","reviewedCommit":"0123456789abcdef0123456789abcdef01234567","patchId":null,"carriedFrom":null}
            """;

        // Act
        RecordedReviewVerdict? read = ReviewValueConverters.VerdictConverter.ConvertFromProvider(stored) as RecordedReviewVerdict;

        // Assert
        read.ShouldNotBeNull().Adjustments.ShouldBeEmpty();
    }

    [Fact]
    public void WhenCarriedToANewHead_KeepsTheAdjustments()
    {
        // Arrange
        RecordedReviewVerdict verdict = Recorded([new ReviewVerdictAdjustment("Dropped a path.")]);

        // Act
        RecordedReviewVerdict carried = verdict.CarryTo(
            "fedcba9876543210fedcba9876543210fedcba98",
            new WorkerRunId(Guid.Parse("00000000-0000-0000-0000-000000000007")));

        // Assert
        carried.ShouldSatisfyAllConditions(
            () => carried.Outcome.ShouldBe(ReviewVerdictOutcome.ApprovedForPerson),
            () => carried.Adjustments.ShouldBe([new ReviewVerdictAdjustment("Dropped a path.")]));
    }

    [Fact]
    public void WhenStoredAndRead_KeepsTheScanFindingAnswers()
    {
        // Arrange
        RecordedReviewVerdict verdict = Recorded(null) with
        {
            ScanFindings = [new ReviewScanFindingAnswer("SF1", ScanFindingDisposition.NotExploitable, "Never called.")],
        };

        // Act
        RecordedReviewVerdict? read = ReviewValueConverters.VerdictConverter.ConvertFromProvider(
            ReviewValueConverters.VerdictConverter.ConvertToProvider(verdict)) as RecordedReviewVerdict;

        // Assert
        read.ShouldNotBeNull().ShouldSatisfyAllConditions(
            () => read.ScanFindings.ShouldBe([new ReviewScanFindingAnswer("SF1", ScanFindingDisposition.NotExploitable, "Never called.")]),
            () => read.ShouldBe(verdict));
    }

    [Fact]
    public void WhenStoredBeforeScanFindingAnswersWereRecorded_ReadsNoScanFindingAnswers()
    {
        // Arrange
        const string stored = """
            {"summary":"Adds the thing.","findings":[],"dimensions":[],"criteria":[],"tests":{"assessment":"adequate","reason":"Covered.","coveringTests":[]},"outcome":"approved","reviewedCommit":"0123456789abcdef0123456789abcdef01234567","patchId":null,"carriedFrom":null,"adjustments":[]}
            """;

        // Act
        RecordedReviewVerdict? read = ReviewValueConverters.VerdictConverter.ConvertFromProvider(stored) as RecordedReviewVerdict;

        // Assert
        read.ShouldNotBeNull().ScanFindings.ShouldBeEmpty();
    }

    [Fact]
    public void WhenCarriedToANewHead_KeepsTheScanFindingAnswers()
    {
        // Arrange
        RecordedReviewVerdict verdict = Recorded(null) with
        {
            ScanFindings = [new ReviewScanFindingAnswer("SF1", ScanFindingDisposition.Advisory, "Reached only in tests.")],
        };

        // Act
        RecordedReviewVerdict carried = verdict.CarryTo(
            "fedcba9876543210fedcba9876543210fedcba98",
            new WorkerRunId(Guid.Parse("00000000-0000-0000-0000-000000000007")));

        // Assert
        carried.ScanFindings.ShouldBe([new ReviewScanFindingAnswer("SF1", ScanFindingDisposition.Advisory, "Reached only in tests.")]);
    }
}
