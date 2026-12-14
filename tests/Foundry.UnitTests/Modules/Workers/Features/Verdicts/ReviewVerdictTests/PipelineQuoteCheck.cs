using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;
using Foundry.Shared;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Workers.Features.Verdicts.ReviewVerdictTests.ReviewVerdictSamples;

namespace Foundry.UnitTests.Modules.Workers.Features.Verdicts.ReviewVerdictTests;

public sealed class PipelineQuoteCheck
{
    private const string TestJob = "test";
    private const string TestLogLine = "Passed!  - Failed: 0, Passed: 812, Skipped: 0";

    private static readonly PipelineFacts.Read Pipeline = new(
        "https://gitlab.example.com/acme/app/-/pipelines/41",
        CommitSha.From("0123456789abcdef0123456789abcdef01234567"),
        [
            new PipelineJob("build", "success", "https://gitlab.example.com/acme/app/-/jobs/1", new PipelineJobLog.Excerpt("Build succeeded.\n")),
            new PipelineJob(TestJob, "success", "https://gitlab.example.com/acme/app/-/jobs/2", new PipelineJobLog.Excerpt($"Running tests\n{TestLogLine}\n")),
            new PipelineJob("lint", "success", null, new PipelineJobLog.OmittedByCap()),
        ]);

    private static JsonObject CriterionFromLog(string status, string job, string quote)
    {
        JsonObject criterion = Criterion("AC1", status);
        criterion["pipelineEvidence"] = new JsonObject { ["job"] = job, ["quote"] = quote };
        return criterion;
    }

    private static ReviewVerdict.Valid Check(JsonObject criterion, PipelineFacts? pipeline) =>
        ReviewVerdict.TryParse(Verdict(criteria: [criterion])).ShouldNotBeNull()
            .CheckAgainst(Facts(checksPassed: true).WithPipelineIfAny(pipeline), PrincipleIds);

    [Fact]
    public void WhenAMetAnswerQuotesALineInTheNamedJobsExcerpt_ItStaysMetWithNoAdjustment()
    {
        // Act
        ReviewVerdict.Valid valid = Check(CriterionFromLog("met", TestJob, "Passed: 812"), Pipeline);

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.ShouldBeEmpty(),
            () => valid.Verdict.Criteria.ShouldHaveSingleItem().Status.ShouldBe(ReviewCriterionStatus.Met),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.Approved));
    }

    [Fact]
    public void WhenAMetAnswerQuotesALineAbsentFromTheExcerpt_ItIsRecordedNotVerifiableWithAnAdjustment()
    {
        // Act
        ReviewVerdict.Valid valid = Check(CriterionFromLog("met", TestJob, "Passed: 900"), Pipeline);

        // Assert
        ReviewCriterionAnswer answer = valid.Verdict.Criteria.ShouldHaveSingleItem();
        valid.ShouldSatisfyAllConditions(
            () => answer.Status.ShouldBe(ReviewCriterionStatus.NotVerifiable),
            () => answer.Evidence.ShouldBe(ReviewVerdict.PipelineQuoteNotFoundEvidence),
            () => valid.Adjustments.ShouldHaveSingleItem().Description.ShouldContain("AC1 met from a quoted job log line"),
            () => valid.Outcome.ShouldBe(ReviewVerdictOutcome.ApprovedForPerson));
    }

    [Fact]
    public void WhenTheQuotedLineIsOnlyInAnotherJobsExcerpt_ItIsRecordedNotVerifiable()
    {
        // Act
        ReviewVerdict.Valid valid = Check(CriterionFromLog("met", "build", "Passed: 812"), Pipeline);

        // Assert
        valid.Verdict.Criteria.ShouldHaveSingleItem().Status.ShouldBe(ReviewCriterionStatus.NotVerifiable);
    }

    [Fact]
    public void WhenTheNamedJobsExcerptWasOmitted_ItIsRecordedNotVerifiable()
    {
        // Act
        ReviewVerdict.Valid valid = Check(CriterionFromLog("met", "lint", "Passed: 812"), Pipeline);

        // Assert
        valid.Verdict.Criteria.ShouldHaveSingleItem().Status.ShouldBe(ReviewCriterionStatus.NotVerifiable);
    }

    [Fact]
    public void WhenThePipelineCouldNotBeRead_AMetAnswerFromALogIsRecordedNotVerifiable()
    {
        // Act
        ReviewVerdict.Valid valid = Check(
            CriterionFromLog("met", TestJob, "Passed: 812"),
            new PipelineFacts.Unreadable("The pull request has no pipeline on its head commit."));

        // Assert
        valid.Verdict.Criteria.ShouldHaveSingleItem().Status.ShouldBe(ReviewCriterionStatus.NotVerifiable);
    }

    [Fact]
    public void WhenTheFactsCarryNoPipeline_AMetAnswerFromALogIsRecordedNotVerifiable()
    {
        // Act
        ReviewVerdict.Valid valid = Check(CriterionFromLog("met", TestJob, "Passed: 812"), pipeline: null);

        // Assert
        valid.Verdict.Criteria.ShouldHaveSingleItem().Status.ShouldBe(ReviewCriterionStatus.NotVerifiable);
    }

    [Fact]
    public void WhenAnUnmetAnswerCitesALogLine_ItStaysUnmet()
    {
        // Act
        ReviewVerdict.Valid valid = Check(CriterionFromLog("unmet", TestJob, "Passed: 900"), Pipeline);

        // Assert
        valid.ShouldSatisfyAllConditions(
            () => valid.Adjustments.ShouldBeEmpty(),
            () => valid.Verdict.Criteria.ShouldHaveSingleItem().Status.ShouldBe(ReviewCriterionStatus.Unmet));
    }

    [Fact]
    public void WhenAMetAnswerCitesALogLine_TheRecordedVerdictKeepsTheCitation()
    {
        // Act
        ReviewVerdict.Valid valid = Check(CriterionFromLog("met", TestJob, "Passed: 812"), Pipeline);

        // Assert
        valid.ToRecorded().Criteria.ShouldHaveSingleItem().PipelineEvidence
            .ShouldBe(new ReviewPipelineEvidence(TestJob, "Passed: 812"));
    }

    [Theory]
    [InlineData("""{"job":"test"}""")]
    [InlineData("""{"job":"test","quote":"x","line":3}""")]
    [InlineData("\"test: Passed\"")]
    public void WhenPipelineEvidenceIsNotAJobAndAQuote_TheVerdictDoesNotParse(string evidence)
    {
        // Arrange
        JsonObject criterion = Criterion("AC1", "met");
        criterion["pipelineEvidence"] = JsonNode.Parse(evidence);

        // Act
        ReviewVerdict? verdict = ReviewVerdict.TryParse(Verdict(criteria: [criterion]));

        // Assert
        verdict.ShouldBeNull();
    }
}

internal static class PipelineFactsTestExtensions
{
    public static SuppliedReviewFacts WithPipelineIfAny(this SuppliedReviewFacts facts, PipelineFacts? pipeline) =>
        pipeline is null ? facts : facts.WithPipeline(pipeline);
}
