using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Reviews;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Reviews.ReviewVerdictCommentTests;

public sealed class ComposeWithDependencyScan
{
    private const string ReviewedCommit = "0123456789abcdef0123456789abcdef01234567";
    private const int ProviderSafeLength = 60_000;

    private static readonly ToolScanStatus[] Scanned = [new(DependencyScanTool.Dotnet, ScanStatus.Scanned)];

    private static IntroducedFinding Finding(int number, string package, ScanSeverity severity, params string[] versions) =>
        new(number, DependencyScanTool.Dotnet, package, versions, severity, $"https://github.com/advisories/GHSA-{number}", ["src/App.csproj"]);

    private static DependencyScanFacts Scan(IReadOnlyList<ToolScanStatus> tools, int preExisting = 0, params IntroducedFinding[] introduced) =>
        new(tools, introduced, preExisting);

    private static RecordedReviewVerdict Verdict(
        IReadOnlyList<ReviewScanFindingAnswer>? answers = null,
        IReadOnlyList<ReviewFinding>? findings = null) =>
        new(
            "Adds a dependency.",
            findings ?? [],
            [],
            [new ReviewCriterionAnswer("AC1", ReviewCriterionStatus.Met, "Done.")],
            new ReviewTests(ReviewTestsAssessment.Adequate, "Covered.", []),
            ReviewVerdictOutcome.ChangesRequested,
            ReviewedCommit,
            PatchId: null,
            ScanFindings: answers);

    [Fact]
    public void ABlockingAnswer_IsListedUnderBlockingAfterTheBlockingFindings()
    {
        // Arrange
        ReviewFinding finding = new("src/Retry.cs", null, ReviewSeverity.Blocking, ReviewCategory.Correctness, null, "Retries forever.");
        DependencyScanFacts scan = Scan(Scanned, 0, Finding(1, "Newtonsoft.Json", ScanSeverity.High, "12.0.1", "12.0.3"));

        // Act
        string comment = ReviewVerdictComment.Compose(
            Verdict([new ReviewScanFindingAnswer("SF1", ScanFindingDisposition.Blocking, "reached from Parser.Load")], [finding]),
            [],
            scan);

        // Assert
        string blocking = comment[comment.IndexOf("**Blocking**", StringComparison.Ordinal)..];
        blocking.ShouldContain("Retries forever.");
        blocking.IndexOf("Retries forever.", StringComparison.Ordinal).ShouldBeLessThan(blocking.IndexOf("- SF1 ", StringComparison.Ordinal));
        comment.ShouldContain("- SF1 Newtonsoft.Json 12.0.1, 12.0.3 https://github.com/advisories/GHSA-1: reached from Parser.Load\n");
    }

    [Fact]
    public void ABlockingAnswerWithNoBlockingFinding_StillRendersTheBlockingHeading()
    {
        // Act
        string comment = ReviewVerdictComment.Compose(
            Verdict([new ReviewScanFindingAnswer("SF1", ScanFindingDisposition.Blocking, "Reachable.")]),
            [],
            Scan(Scanned, 0, Finding(1, "Lib", ScanSeverity.High, "1.0")));

        // Assert
        comment.ShouldContain("**Blocking**\n- SF1 Lib 1.0");
    }

    [Fact]
    public void AdvisoryAndNotExploitableAnswers_AreNotListedUnderBlocking()
    {
        // Act
        string comment = ReviewVerdictComment.Compose(
            Verdict(
            [
                new ReviewScanFindingAnswer("SF1", ScanFindingDisposition.Advisory, "Maybe."),
                new ReviewScanFindingAnswer("SF2", ScanFindingDisposition.NotExploitable, "Never reached."),
            ]),
            [],
            Scan(Scanned, 0, Finding(1, "A", ScanSeverity.Low, "1.0"), Finding(2, "B", ScanSeverity.Critical, "2.0")));

        // Assert
        comment.ShouldSatisfyAllConditions(
            () => comment.ShouldNotContain("**Blocking**"),
            () => comment.ShouldContain("- SF1 (low, advisory) A 1.0 https://github.com/advisories/GHSA-1: Maybe.\n"),
            () => comment.ShouldContain("- SF2 (critical, not_exploitable) B 2.0 https://github.com/advisories/GHSA-2: Never reached.\n"));
    }

    [Fact]
    public void AFindingOverTheCap_ReadsNotSuppliedToReview()
    {
        // Arrange: SF1 is the only low finding, so the cap leaves it out.
        List<IntroducedFinding> findings =
        [
            Finding(1, "Lib", ScanSeverity.Low, "1.0"),
            .. Enumerable.Range(2, DependencyScanFacts.MaxReviewedFindings).Select(n => Finding(n, "Lib", ScanSeverity.High, "1.0")),
        ];

        // Act
        string comment = ReviewVerdictComment.Compose(Verdict(), [], Scan(Scanned, 0, [.. findings]));

        // Assert
        comment.ShouldSatisfyAllConditions(
            () => comment.ShouldContain("- SF1 (low, not supplied to review) Lib 1.0"),
            () => comment.ShouldContain("- SF2 (high, not answered) Lib 1.0"));
    }

    [Fact]
    public void TheDetailsBlock_FollowsCriteriaEvidenceAndPrecedesTests_WithEachFindingAndThePreExistingCount()
    {
        // Act
        string comment = ReviewVerdictComment.Compose(
            Verdict(), [], Scan(Scanned, 3, Finding(1, "Lib", ScanSeverity.Moderate, "1.0")));

        // Assert
        comment.ShouldSatisfyAllConditions(
            () => comment.ShouldContain("<details><summary>Dependency scan</summary>\n\n- dotnet: scanned\n"),
            () => comment.ShouldContain("- SF1 (moderate, not answered) Lib 1.0 https://github.com/advisories/GHSA-1\n"),
            () => comment.ShouldContain("- 3 pre-existing findings, not caused by this change\n\n</details>\n"),
            () => comment.IndexOf("Criteria evidence", StringComparison.Ordinal)
                .ShouldBeLessThan(comment.IndexOf("Dependency scan</summary>", StringComparison.Ordinal)),
            () => comment.IndexOf("Dependency scan</summary>", StringComparison.Ordinal)
                .ShouldBeLessThan(comment.IndexOf("<summary>Tests:", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(nameof(ScanStatus.Unchanged), "- dotnet: dependencies unchanged\n")]
    [InlineData(nameof(ScanStatus.NotApplicable), "- dotnet: not applicable\n")]
    [InlineData(nameof(ScanStatus.Scanned), "- dotnet: scanned\n")]
    public void EachToolStatus_HasItsOwnLine(string statusName, string line)
    {
        // Arrange
        ScanStatus status = statusName switch
        {
            nameof(ScanStatus.Unchanged) => ScanStatus.Unchanged,
            nameof(ScanStatus.NotApplicable) => ScanStatus.NotApplicable,
            _ => ScanStatus.Scanned,
        };

        // Act
        string comment = ReviewVerdictComment.Compose(Verdict(), [], Scan([new(DependencyScanTool.Dotnet, status)]));

        // Assert
        comment.ShouldSatisfyAllConditions(
            () => comment.ShouldContain(line),
            () => comment.ShouldNotContain("**Blocking**"),
            () => comment.ShouldContain("- 0 pre-existing findings, not caused by this change"));
    }

    [Theory]
    [InlineData(ScanFailureReason.Restore, "restore")]
    [InlineData(ScanFailureReason.ToolError, "tool_error")]
    [InlineData(ScanFailureReason.MalformedOutput, "malformed_output")]
    [InlineData(ScanFailureReason.Timeout, "timeout")]
    public void AFailedToolWithNoFindings_ShowsOnlyItsFailureLineAndTheCount(ScanFailureReason reason, string token)
    {
        // Act
        string comment = ReviewVerdictComment.Compose(
            Verdict(), [], Scan([new(DependencyScanTool.Dotnet, ScanStatus.Failed(reason))]));

        // Assert
        comment.ShouldContain($"<details><summary>Dependency scan</summary>\n\n- dotnet: failed ({token})\n- 0 pre-existing findings");
    }

    [Fact]
    public void AnOverLongComment_DropsTheDetailsBlockWithTheNoteButKeepsTheBlockingScanLines()
    {
        // Arrange
        IntroducedFinding[] introduced = [.. Enumerable.Range(1, 400).Select(i => Finding(i, $"Pkg{i}" + new string('p', 200), ScanSeverity.High, "1.0"))];
        ReviewScanFindingAnswer[] answers =
        [
            new("SF1", ScanFindingDisposition.Blocking, "Reachable."),
            new("SF400", ScanFindingDisposition.Blocking, "Reachable."),
        ];

        // Act
        string comment = ReviewVerdictComment.Compose(Verdict(answers), [], Scan(Scanned, 0, introduced));

        // Assert
        comment.ShouldSatisfyAllConditions(
            () => comment.Length.ShouldBeLessThanOrEqualTo(ProviderSafeLength),
            () => comment.ShouldNotContain("Dependency scan</summary>"),
            () => comment.ShouldContain("_Criteria evidence and the tests assessment are omitted for length._"),
            () => comment.ShouldContain("- SF1 Pkg1p"),
            () => comment.ShouldContain("- SF400 Pkg400p"));
    }

    [Fact]
    public void WithoutScanFacts_TheCommentIsIdenticalToTheOneComposedWithoutThem()
    {
        // Arrange
        RecordedReviewVerdict verdict = Verdict([new ReviewScanFindingAnswer("SF1", ScanFindingDisposition.Blocking, "Reachable.")]);

        // Act
        string withNull = ReviewVerdictComment.Compose(verdict, [], null);

        // Assert
        withNull.ShouldSatisfyAllConditions(
            () => withNull.ShouldBe(ReviewVerdictComment.Compose(verdict, [])),
            () => withNull.ShouldBe(ReviewVerdictComment.Compose(verdict)),
            () => withNull.ShouldNotContain("Dependency scan"),
            () => withNull.ShouldNotContain("SF1"));
    }
}
