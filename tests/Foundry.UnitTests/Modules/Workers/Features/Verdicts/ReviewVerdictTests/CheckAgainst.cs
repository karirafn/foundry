using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Workers.Features.Verdicts.ReviewVerdictTests.ReviewVerdictSamples;

namespace Foundry.UnitTests.Modules.Workers.Features.Verdicts.ReviewVerdictTests;

public sealed class CheckAgainst
{
    private static ReviewVerdict.Valid Check(JsonObject output, SuppliedReviewFacts? facts = null) =>
        ReviewVerdict.TryParse(output).ShouldNotBeNull().CheckAgainst(facts ?? Facts(), PrincipleIds);

    private static string SingleAdjustmentOf(ReviewVerdict.Valid valid) =>
        valid.Adjustments.ShouldHaveSingleItem().Description;

    [Fact]
    public void WhenADimensionIsCheckedWithNoFindingInIt_RecordsItClearWithNoAdjustment()
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(dimensionStatuses: new() { ["security"] = "checked" }));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.ShouldBeEmpty(),
            () => valid.Verdict.Dimensions.Single(dimension => dimension.Category == ReviewCategory.Security)
                .Status.ShouldBe(ReviewDimensionStatus.Clear),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.Approved));
    }

    [Fact]
    public void WhenADimensionIsNotApplicableWithNoFindingInIt_RecordsItNotApplicable()
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(dimensionStatuses: new() { ["security"] = "not_applicable" }));

        // Assert
        valid.Verdict.Dimensions.Single(dimension => dimension.Category == ReviewCategory.Security)
            .Status.ShouldBe(ReviewDimensionStatus.NotApplicable);
    }

    [Theory]
    [InlineData("checked")]
    [InlineData("not_applicable")]
    public void WhenOnlyACriterionIsUnmet_RecordsTheCriteriaDimensionFindingsWithNoAdjustment(string status)
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(
            dimensionStatuses: new() { ["criteria"] = status },
            criteria: [Criterion("AC1", "unmet")]));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.ShouldBeEmpty(),
            () => valid.Verdict.Dimensions.Single(dimension => dimension.Category == ReviewCategory.Criteria)
                .Status.ShouldBe(ReviewDimensionStatus.Findings),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ChangesRequested));
    }

    [Theory]
    [InlineData("checked")]
    [InlineData("not_applicable")]
    public void WhenADimensionHasABlockingFindingInIt_RecordsItFindingsWithNoAdjustmentAndRequestsChanges(string status)
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(
            findings: [Finding("security")],
            dimensionStatuses: new() { ["security"] = status }));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.ShouldBeEmpty(),
            () => valid.Verdict.Dimensions.Single(dimension => dimension.Category == ReviewCategory.Security)
                .Status.ShouldBe(ReviewDimensionStatus.Findings),
            () => valid.BlockingFindings.ShouldHaveSingleItem(),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ChangesRequested));
    }

    [Fact]
    public void WhenTheOnlyFindingIsAdvisoryAndFiledUnderAnotherDimension_ApprovesWithNoAdjustment()
    {
        // Act
        ReviewVerdict.Valid valid = Check(
            Verdict(
                findings: [Finding("design", severity: "advisory")],
                dimensionStatuses: new() { ["quality"] = "checked" },
                criteria: [Criterion("AC1", "met")]),
            Facts(checksPassed: true));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.ShouldBeEmpty(),
            () => valid.Verdict.Dimensions.Single(dimension => dimension.Category == ReviewCategory.Design)
                .Status.ShouldBe(ReviewDimensionStatus.Findings),
            () => valid.Verdict.Dimensions.Single(dimension => dimension.Category == ReviewCategory.Quality)
                .Status.ShouldBe(ReviewDimensionStatus.Clear),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.Approved));
    }

    [Fact]
    public void WhenADimensionIsClearBesideOnlyAnAdvisoryFindingInIt_RecordsNoAdjustment()
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(findings: [Finding("correctness", severity: "advisory")]));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.ShouldBeEmpty(),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.Approved));
    }

    [Theory]
    [InlineData("quality")]
    [InlineData("design")]
    [InlineData("conventions")]
    public void WhenABlockingRuleBackedFindingCitesNoRule_DemotesItToAdvisory(string category)
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(findings: [Finding(category)], dimensionStatuses: new() { [category] = "checked" }));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => SingleAdjustmentOf(valid).ShouldContain($"blocking {category} finding 1 (src/a.cs) cites no rule"),
            () => valid.Verdict.Findings.ShouldHaveSingleItem().Severity.ShouldBe(ReviewSeverity.Advisory),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ApprovedForPerson));
    }

    [Fact]
    public void WhenABlockingRuleBackedFindingCitesBothRuleForms_KeepsThePrincipleAndDropsTheConvention()
    {
        // Arrange
        JsonObject rule = new() { ["principle"] = "design.1", ["file"] = "CLAUDE.md", ["quote"] = "No var." };

        // Act
        ReviewVerdict.Valid valid = Check(Verdict(findings: [Finding("design", rule: rule)], dimensionStatuses: new() { ["design"] = "checked" }));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => SingleAdjustmentOf(valid).ShouldContain("both a principle and a convention file"),
            () => valid.Verdict.Findings.ShouldHaveSingleItem().Rule.ShouldBe(new ReviewRule("design.1", null, null)),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ChangesRequested));
    }

    [Fact]
    public void WhenAnAdvisoryFindingCitesBothRuleForms_RecordsNoAdjustment()
    {
        // Arrange
        JsonObject rule = new() { ["principle"] = "design.1", ["file"] = "CLAUDE.md", ["quote"] = "No var." };

        // Act / Assert
        Check(Verdict(findings: [Finding("design", severity: "advisory", rule: rule)])).Adjustments.ShouldBeEmpty();
    }

    [Fact]
    public void WhenABlockingCorrectnessFindingCitesNoRule_RecordsNoAdjustment()
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(findings: [Finding("correctness")], dimensionStatuses: new() { ["correctness"] = "checked" }));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.ShouldBeEmpty(),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ChangesRequested));
    }

    [Fact]
    public void WhenABlockingFindingCitesAPrincipleTheRoleDoesNotHave_DropsTheRuleAndDemotesTheFinding()
    {
        // Arrange
        JsonObject rule = new() { ["principle"] = "design.99" };

        // Act
        ReviewVerdict.Valid valid = Check(Verdict(findings: [Finding("design", rule: rule)], dimensionStatuses: new() { ["design"] = "checked" }));

        // Assert
        ReviewFinding finding = valid.Verdict.Findings.ShouldHaveSingleItem();
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.Select(adjustment => adjustment.Description).ShouldSatisfyAllConditions(
                descriptions => descriptions.Count().ShouldBe(2),
                descriptions => descriptions.First().ShouldContain("'design.99', which is not a principle id of the role"),
                descriptions => descriptions.Last().ShouldContain("cites no rule")),
            () => finding.Rule.ShouldBeNull(),
            () => finding.Severity.ShouldBe(ReviewSeverity.Advisory),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ApprovedForPerson));
    }

    [Fact]
    public void WhenAnAdvisoryFindingCitesAPrincipleTheRoleDoesNotHave_DropsTheRule()
    {
        // Arrange
        JsonObject rule = new() { ["principle"] = "design.99" };

        // Act
        ReviewVerdict.Valid valid = Check(Verdict(findings: [Finding("correctness", severity: "advisory", rule: rule)]));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => SingleAdjustmentOf(valid).ShouldContain("'design.99'"),
            () => valid.Verdict.Findings.ShouldHaveSingleItem().Rule.ShouldBeNull());
    }

    [Theory]
    [InlineData("CLAUDE.md", "")]
    [InlineData("", "No var.")]
    [InlineData(null, "No var.")]
    public void WhenABlockingConventionRuleHasAnEmptyFileOrQuote_DropsTheRuleAndDemotesTheFinding(string? file, string quote)
    {
        // Arrange
        JsonObject rule = new() { ["quote"] = quote };

        if (file is not null)
        {
            rule["file"] = file;
        }

        // Act
        ReviewVerdict.Valid valid = Check(Verdict(findings: [Finding("conventions", rule: rule)], dimensionStatuses: new() { ["conventions"] = "checked" }));

        // Assert
        ReviewFinding finding = valid.Verdict.Findings.ShouldHaveSingleItem();
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.Select(adjustment => adjustment.Description).ShouldSatisfyAllConditions(
                descriptions => descriptions.Count().ShouldBe(2),
                descriptions => descriptions.First().ShouldContain("without both a file and a quote"),
                descriptions => descriptions.Last().ShouldContain("cites no rule")),
            () => finding.Rule.ShouldBeNull(),
            () => finding.Severity.ShouldBe(ReviewSeverity.Advisory));
    }

    [Fact]
    public void WhenABlockingConventionsFindingCitesAFileAndQuote_RecordsNoAdjustment()
    {
        // Arrange
        JsonObject rule = new() { ["file"] = "CLAUDE.md", ["quote"] = "No var." };

        // Act
        ReviewVerdict.Valid valid = Check(Verdict(findings: [Finding("conventions", rule: rule)], dimensionStatuses: new() { ["conventions"] = "checked" }));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.ShouldBeEmpty(),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ChangesRequested));
    }

    [Fact]
    public void WhenASuppliedCriterionIsNotAnswered_AddsItNotVerifiable()
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(criteria: [Criterion("AC1", "met")]), Facts(criteriaCount: 3));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => SingleAdjustmentOf(valid).ShouldContain("does not answer criteria AC2, AC3"),
            () => valid.Verdict.Criteria.ShouldBe([
                new ReviewCriterionAnswer("AC1", ReviewCriterionStatus.Met, "See tests."),
                new ReviewCriterionAnswer("AC2", ReviewCriterionStatus.NotVerifiable, ReviewVerdict.NotAnsweredEvidence),
                new ReviewCriterionAnswer("AC3", ReviewCriterionStatus.NotVerifiable, ReviewVerdict.NotAnsweredEvidence),
            ]),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ApprovedForPerson));
    }

    [Theory]
    [InlineData("met", "unmet", "unmet")]
    [InlineData("unmet", "met", "unmet")]
    [InlineData("met", "not_verifiable", "not_verifiable")]
    [InlineData("covered_by_checks", "not_verifiable", "not_verifiable")]
    [InlineData("met", "covered_by_checks", "covered_by_checks")]
    public void WhenACriterionIsAnsweredTwice_KeepsTheLeastFavourableAnswer(string first, string second, string kept)
    {
        // Act
        ReviewVerdict.Valid valid = Check(
            Verdict(criteria: [Criterion("AC1", first), Criterion("AC1", second)]),
            Facts(checksPassed: true));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => SingleAdjustmentOf(valid).ShouldContain("criterion AC1 more than once"),
            () => valid.Verdict.Criteria.ShouldHaveSingleItem().Status
                .ShouldBe(ReviewVerdict.CriterionStatusTokens[kept]));
    }

    [Fact]
    public void WhenAnUnsuppliedCriterionIsAnswered_DropsTheAnswer()
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(criteria: [Criterion("AC1", "met"), Criterion("AC2", "unmet")]));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => SingleAdjustmentOf(valid).ShouldContain("AC2, which was not supplied"),
            () => valid.Verdict.Criteria.ShouldHaveSingleItem().Id.ShouldBe("AC1"),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ApprovedForPerson));
    }

    [Fact]
    public void WhenNoCriteriaWereSuppliedAndNoneAreAnswered_RecordsNoAdjustment()
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(criteria: []), Facts(criteriaCount: 0));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.ShouldBeEmpty(),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ApprovedForPerson));
    }

    [Fact]
    public void WhenTheFlagIsSetAndAdequateTestsNameNoCoveringTest_KeepsTheAssessment()
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(coveringTests: []), Facts(productionWithoutTests: true));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => SingleAdjustmentOf(valid).ShouldContain("names no covering test"),
            () => valid.Verdict.Tests.Assessment.ShouldBe(ReviewTestsAssessment.Adequate),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ApprovedForPerson));
    }

    [Fact]
    public void WhenTheFlagIsSetAndAdequateTestsNameAPathThatIsNotATest_DropsThePath()
    {
        // Act
        ReviewVerdict.Valid valid = Check(
            Verdict(coveringTests: new JsonArray("tests/a_test.go", "src/a.cs")),
            Facts(productionWithoutTests: true));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => SingleAdjustmentOf(valid).ShouldContain("'src/a.cs' as a covering test, which is not a test path"),
            () => valid.Verdict.Tests.CoveringTests.ShouldBe(["tests/a_test.go"]));
    }

    [Fact]
    public void WhenTheFlagIsSetAndEveryCoveringPathIsDropped_AlsoRecordsThatNoCoveringTestIsNamed()
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(coveringTests: new JsonArray("src/a.cs")), Facts(productionWithoutTests: true));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.Select(adjustment => adjustment.Description).ShouldSatisfyAllConditions(
                descriptions => descriptions.Count().ShouldBe(2),
                descriptions => descriptions.First().ShouldContain("'src/a.cs'"),
                descriptions => descriptions.Last().ShouldContain("names no covering test")),
            () => valid.Verdict.Tests.CoveringTests.ShouldBeEmpty(),
            () => valid.Verdict.Tests.Assessment.ShouldBe(ReviewTestsAssessment.Adequate));
    }

    [Fact]
    public void WhenTheFlagIsSetAndAdequateTestsNameOnlyTestPaths_RecordsNoAdjustment()
    {
        // Act / Assert
        Check(Verdict(coveringTests: new JsonArray("tests/existing_test.go")), Facts(productionWithoutTests: true))
            .Adjustments.ShouldBeEmpty();
    }

    [Fact]
    public void WhenTheFlagIsNotSet_DoesNotCheckTheCoveringTests()
    {
        // Act / Assert
        Check(Verdict(coveringTests: new JsonArray("src/a.cs")), Facts()).Adjustments.ShouldBeEmpty();
    }

    [Fact]
    public void WhenTheFlagIsSetAndTestsAreMissing_RequestsChanges()
    {
        // Act / Assert
        Check(Verdict(assessment: "missing", coveringTests: []), Facts(productionWithoutTests: true))
            .Outcome.ShouldBe(ReviewVerdictOutcome.ChangesRequested);
    }

    [Fact]
    public void WhenSeveralRulesAreBroken_RecordsEveryAdjustmentInCheckOrder()
    {
        // Act
        ReviewVerdict.Valid valid = Check(
            Verdict(
                findings: [Finding("quality")],
                criteria: [Criterion("AC9", "met")],
                coveringTests: []),
            Facts(productionWithoutTests: true));

        // Assert
        valid.Adjustments.Select(adjustment => adjustment.Description).ShouldSatisfyAllConditions(
            descriptions => descriptions.Count().ShouldBe(4),
            descriptions => descriptions.ElementAt(0).ShouldContain("cites no rule"),
            descriptions => descriptions.ElementAt(1).ShouldContain("AC9, which was not supplied"),
            descriptions => descriptions.ElementAt(2).ShouldContain("does not answer criteria AC1"),
            descriptions => descriptions.ElementAt(3).ShouldContain("names no covering test"));
    }

    [Fact]
    public void WhenOnlyACriterionIsUnmet_RecordsTheTestsDimensionClear()
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(
            dimensionStatuses: new() { ["tests"] = "checked" },
            criteria: [Criterion("AC1", "unmet")]));

        // Assert
        valid.Verdict.Dimensions.Single(dimension => dimension.Category == ReviewCategory.Tests)
            .Status.ShouldBe(ReviewDimensionStatus.Clear);
    }

    [Fact]
    public void WhenAnUnmetCriterionIsBesideABlockingCriteriaFinding_RequestsChangesWithNoAdjustment()
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(
            findings: [Finding("criteria")],
            dimensionStatuses: new() { ["criteria"] = "checked" },
            criteria: [Criterion("AC1", "unmet")]));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.ShouldBeEmpty(),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ChangesRequested));
    }

    [Fact]
    public void WhenEveryCriterionIsMetAndNoCriteriaFindingIsFiled_RecordsTheCriteriaDimensionClearAndApproves()
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(
            findings: [Finding("correctness", severity: "advisory")],
            dimensionStatuses: new() { ["criteria"] = "checked" },
            criteria: [Criterion("AC1", "met")]));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.ShouldBeEmpty(),
            () => valid.Verdict.Dimensions.Single(dimension => dimension.Category == ReviewCategory.Criteria)
                .Status.ShouldBe(ReviewDimensionStatus.Clear),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.Approved));
    }

    [Fact]
    public void WhenACoveringPathIsNotATestAndFindingsAreOnlyAdvisory_ApprovesForAPersonWithThePathDropped()
    {
        // Act
        ReviewVerdict.Valid valid = Check(
            Verdict(
                findings: [Finding("correctness", severity: "advisory")],
                coveringTests: new JsonArray("tests/a_test.go", "scripts/check_test.sh")),
            Facts(productionWithoutTests: true));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => SingleAdjustmentOf(valid).ShouldContain("'scripts/check_test.sh'"),
            () => valid.Verdict.Tests.CoveringTests.ShouldBe(["tests/a_test.go"]),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ApprovedForPerson));
    }

    [Fact]
    public void WhenAccepted_RecordsTheReviewedCommitPatchIdAndOutcome()
    {
        // Arrange
        SuppliedReviewFacts facts = Facts();

        // Act
        RecordedReviewVerdict recorded = Check(Verdict(), facts).ToRecorded();

        // Assert
        recorded.ShouldSatisfyAllConditions(
            () => recorded.Outcome.ShouldBe(ReviewVerdictOutcome.Approved),
            () => recorded.ReviewedCommit.ShouldBe(facts.ReviewedCommit.Value),
            () => recorded.PatchId.ShouldBe(facts.PatchId!.Value.Value),
            () => recorded.Summary.ShouldBe("Adds the thing."),
            () => recorded.Adjustments.ShouldBeEmpty());
    }

    [Fact]
    public void WhenAdjusted_RecordsTheAdjustments()
    {
        // Act
        RecordedReviewVerdict recorded = Check(Verdict(findings: [Finding("quality")])).ToRecorded();

        // Assert
        recorded.Adjustments.ShouldHaveSingleItem().Description.ShouldContain("cites no rule");
    }

    [Fact]
    public void WhenEverySuppliedScanFindingIsAnsweredOnce_KeepsTheAnswersWithNoAdjustment()
    {
        // Act
        ReviewVerdict.Valid valid = Check(
            Verdict(scanFindings: [ScanAnswer("SF1", "not_exploitable"), ScanAnswer("SF2", "advisory")]),
            Facts().WithDependencyScan(ScanIntroducing(2)));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.ShouldBeEmpty(),
            () => valid.Verdict.ScanFindings.Select(answer => answer.Id).ShouldBe(["SF1", "SF2"]),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.Approved));
    }

    [Fact]
    public void WhenASuppliedScanFindingIsNotAnswered_AddsNoAnswerAndApprovesForAPerson()
    {
        // Act
        ReviewVerdict.Valid valid = Check(
            Verdict(scanFindings: [ScanAnswer("SF2", "not_exploitable")]),
            Facts().WithDependencyScan(ScanIntroducing(3)));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => SingleAdjustmentOf(valid).ShouldBe("Review verdict does not answer scan findings SF1, SF3; a person approves"),
            () => valid.Verdict.ScanFindings.ShouldHaveSingleItem().Id.ShouldBe("SF2"),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ApprovedForPerson));
    }

    [Fact]
    public void WhenTheScanExceedsTheCap_NamesTheFindingsNotSuppliedApartFromThoseNotAnswered()
    {
        // Arrange: SF1 is low, so it is the one left out; SF2 is supplied and unanswered.
        DependencyScanFacts scan = ScanIntroducing(
            DependencyScanFacts.MaxReviewedFindings + 1, n => n == 1 ? ScanSeverity.Low : ScanSeverity.High);
        JsonArray answers = [.. Enumerable.Range(3, DependencyScanFacts.MaxReviewedFindings - 1)
            .Select(n => (JsonNode)ScanAnswer($"SF{n}", "advisory"))];

        // Act
        ReviewVerdict.Valid valid = Check(Verdict(scanFindings: answers), Facts().WithDependencyScan(scan));

        // Assert
        valid.Adjustments.Select(adjustment => adjustment.Description).ShouldBe(
        [
            "Review verdict does not answer scan findings SF2; a person approves",
            "Dependency scan findings SF1 were not supplied to the review because the cap of 200 findings was reached; a person approves",
        ]);
    }

    [Fact]
    public void WhenTheScanHasExactlyTheCap_AddsNoOverflowAdjustment()
    {
        // Act
        ReviewVerdict.Valid valid = Check(
            Verdict(scanFindings: [ScanAnswer("SF1", "advisory")]),
            Facts().WithDependencyScan(ScanIntroducing(DependencyScanFacts.MaxReviewedFindings)));

        // Assert
        valid.Adjustments.ShouldNotContain(adjustment => adjustment.Description.Contains("cap of", StringComparison.Ordinal));
    }

    [Fact]
    public void WhenAnOverCapScanFindingIsAnswered_DropsTheAnswer()
    {
        // Arrange
        DependencyScanFacts scan = ScanIntroducing(
            DependencyScanFacts.MaxReviewedFindings + 1, n => n == 1 ? ScanSeverity.Low : ScanSeverity.High);

        // Act
        ReviewVerdict.Valid valid = Check(Verdict(scanFindings: [ScanAnswer("SF1", "advisory")]), Facts().WithDependencyScan(scan));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Verdict.ScanFindings.ShouldBeEmpty(),
            () => valid.Adjustments.ShouldContain(adjustment => adjustment.Description.Contains("SF1, which was not supplied", StringComparison.Ordinal)));
    }

    [Fact]
    public void WhenAnUnsuppliedScanFindingIsAnswered_DropsTheAnswer()
    {
        // Act
        ReviewVerdict.Valid valid = Check(
            Verdict(scanFindings: [ScanAnswer("SF1", "advisory"), ScanAnswer("SF2", "advisory"), ScanAnswer("SF3", "blocking")]),
            Facts().WithDependencyScan(ScanIntroducing(2)));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => SingleAdjustmentOf(valid).ShouldBe(
                "Review verdict answers scan finding SF3, which was not supplied to the run; the answer is dropped"),
            () => valid.Verdict.ScanFindings.Select(answer => answer.Id).ShouldBe(["SF1", "SF2"]),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ApprovedForPerson));
    }

    [Theory]
    [InlineData("not_exploitable", "blocking", "blocking")]
    [InlineData("blocking", "advisory", "blocking")]
    [InlineData("advisory", "not_exploitable", "advisory")]
    public void WhenAScanFindingIsAnsweredTwice_KeepsTheLeastFavourableAnswer(string first, string second, string kept)
    {
        // Act
        ReviewVerdict.Valid valid = Check(
            Verdict(scanFindings: [ScanAnswer("SF1", first), ScanAnswer("SF1", second)]),
            Facts().WithDependencyScan(ScanIntroducing(1)));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => SingleAdjustmentOf(valid).ShouldBe(
                "Review verdict answers scan finding SF1 more than once; the least favourable answer is kept"),
            () => valid.Verdict.ScanFindings.ShouldHaveSingleItem().Disposition
                .ShouldBe(ReviewVerdict.DispositionTokens[kept]));
    }

    [Fact]
    public void WhenNoScanFindingWasSuppliedAndNoneIsAnswered_RecordsNoAdjustment()
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(scanFindings: []), Facts());

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.ShouldBeEmpty(),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.Approved));
    }

    [Fact]
    public void WhenTheRunHadNoScanAndAScanFindingIsAnswered_DropsTheAnswer()
    {
        // Act
        ReviewVerdict.Valid valid = Check(Verdict(scanFindings: [ScanAnswer("SF1", "blocking")]), Facts());

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => SingleAdjustmentOf(valid).ShouldContain("scan finding SF1, which was not supplied"),
            () => valid.Verdict.ScanFindings.ShouldBeEmpty(),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ApprovedForPerson));
    }

    [Fact]
    public void WhenTheScanIntroducedNothingAndAScanFindingIsAnswered_DropsTheAnswer()
    {
        // Act
        ReviewVerdict.Valid valid = Check(
            Verdict(scanFindings: [ScanAnswer("SF1", "advisory")]),
            Facts().WithDependencyScan(DependencyScanFacts.Unchanged()));

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => SingleAdjustmentOf(valid).ShouldContain("scan finding SF1, which was not supplied"),
            () => valid.Verdict.ScanFindings.ShouldBeEmpty());
    }

    [Fact]
    public void WhenAccepted_RecordsTheScanFindingAnswers()
    {
        // Act
        RecordedReviewVerdict recorded = Check(
                Verdict(scanFindings: [ScanAnswer("SF1", "not_exploitable")]),
                Facts().WithDependencyScan(ScanIntroducing(1)))
            .ToRecorded();

        // Assert
        recorded.ScanFindings.ShouldBe([new ReviewScanFindingAnswer("SF1", ScanFindingDisposition.NotExploitable, "Not reached.")]);
    }
}
