using System.Net;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Testing;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.GitLabHttpClientTests;

public sealed class GetJobPipelineTestReportAsync
{
    private static readonly Uri ApiBaseUrl = new("https://gitlab.com/api/v4");

    private static RepositorySlug Slug => RepositorySlug.Create("group/project").ValueOrThrow();

    private static string JobRoute => $"/jobs/{GitLabTestReportExample.JobId}";

    private static string TestReportRoute => $"/pipelines/{GitLabTestReportExample.PipelineId}/test_report";

    private static FakeHandler Handler(string testReport) =>
        new FakeHandler(HttpStatusCode.NotFound, "{}")
            .WithRoute(JobRoute, HttpStatusCode.OK, GitLabTestReportExample.Job)
            .WithRoute(TestReportRoute, HttpStatusCode.OK, testReport);

    private static async Task<CiTestReport> ActAsync(HttpMessageHandler handler) =>
        await new GitLabHttpClient(
                new HttpClient(handler),
                NullLogger<GitLabHttpClient>.Instance,
                new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
                new InMemoryProviderRateBudget(),
                TimeProvider.System)
            .GetJobPipelineTestReportAsync(
                ApiBaseUrl,
                Slug,
                GitLabTestReportExample.JobId,
                "glpat-token",
                TestContext.Current.CancellationToken);

    [Fact]
    public async Task WhenTheReportHasAFailedTestCase_ReturnsItsNameClassMessageAndStackTraceUnderItsSuite()
    {
        // Act
        CiTestReport report = await ActAsync(Handler(GitLabTestReportExample.FailedTestReport()));

        // Assert
        CiTestSuite suite = report.ShouldBeOfType<CiTestReport.Available>().Suites.ShouldHaveSingleItem();
        suite.ShouldSatisfyAllConditions(
            () => suite.Name.ShouldBe("Secure"),
            () => suite.FailedTests.ShouldBe([
                new FailedTest(
                    "Security Reports can create an auto-remediation MR",
                    "Expected: true\nActual: false",
                    "vulnerability_management_spec",
                    "at vulnerability_management_spec.rb:12\nat vulnerability_management_spec.rb:40"),
            ]));
    }

    [Fact]
    public async Task WhenATestCaseErrored_ReturnsItAsFailed()
    {
        // Act
        CiTestReport report = await ActAsync(Handler(GitLabTestReportExample.FailedTestReport("error")));

        // Assert
        report.ShouldBeOfType<CiTestReport.Available>().Suites.ShouldHaveSingleItem().FailedTests
            .ShouldHaveSingleItem().Name.ShouldBe("Security Reports can create an auto-remediation MR");
    }

    [Fact]
    public async Task WhenEveryTestCasePassed_ReturnsTheSuiteWithNoFailedTests()
    {
        // Act
        CiTestReport report = await ActAsync(Handler(GitLabTestReportExample.TestReport));

        // Assert
        report.ShouldBeOfType<CiTestReport.Available>().Suites.ShouldHaveSingleItem().FailedTests.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheReportIsRead_ReturnsEachSuitesTotalCount()
    {
        // Act
        CiTestReport report = await ActAsync(Handler(GitLabTestReportExample.TestReport));

        // Assert
        report.ShouldBeOfType<CiTestReport.Available>().Suites.ShouldHaveSingleItem().TotalCount.ShouldBe(1);
    }

    [Fact]
    public async Task WhenASuiteHoldsNoTestCases_ReturnsItAsHoldingNoTestCases()
    {
        // Arrange: the shape of a report whose job published TRX files as reports:junit.
        const string Report = """
            { "total_count": 0, "test_suites": [
              { "name": "test", "total_count": 0, "success_count": 0, "failed_count": 0, "error_count": 0, "suite_error": null, "test_cases": [] }
            ] }
            """;

        // Act
        CiTestReport result = await ActAsync(Handler(Report));

        // Assert
        CiTestSuite suite = result.ShouldBeOfType<CiTestReport.Available>().Suites.ShouldHaveSingleItem();
        suite.ShouldSatisfyAllConditions(
            () => suite.HoldsNoTestCases.ShouldBeTrue(),
            () => suite.SuiteError.ShouldBeNull());
    }

    [Fact]
    public async Task WhenASuiteHasNoTotalCount_CountsItsTestCases()
    {
        // Arrange
        const string Report = """
            { "test_suites": [ { "name": "test", "test_cases": [
              { "status": "success", "name": "Adds" }, null, { "status": "failed", "name": "Subtracts" }
            ] } ] }
            """;

        // Act
        CiTestReport result = await ActAsync(Handler(Report));

        // Assert
        result.ShouldBeOfType<CiTestReport.Available>().Suites.ShouldHaveSingleItem().TotalCount.ShouldBe(2);
    }

    [Fact]
    public async Task WhenASuiteCarriesASuiteError_ReturnsIt()
    {
        // Arrange
        const string Report = """
            { "test_suites": [ { "name": "test", "total_count": 0, "suite_error": "JUnit XML parsing failed", "test_cases": [] } ] }
            """;

        // Act
        CiTestReport result = await ActAsync(Handler(Report));

        // Assert
        result.ShouldBeOfType<CiTestReport.Available>().Suites.ShouldHaveSingleItem().SuiteError
            .ShouldBe("JUnit XML parsing failed");
    }

    [Fact]
    public async Task WhenASuiteErrorIsBlank_ReturnsNoSuiteError()
    {
        // Arrange
        const string Report = """
            { "test_suites": [ { "name": "test", "total_count": 0, "suite_error": "  ", "test_cases": [] } ] }
            """;

        // Act
        CiTestReport result = await ActAsync(Handler(Report));

        // Assert
        result.ShouldBeOfType<CiTestReport.Available>().Suites.ShouldHaveSingleItem().SuiteError.ShouldBeNull();
    }

    [Fact]
    public async Task WhenATestCaseHasNoOutputOrStackTrace_ReturnsThemEmpty()
    {
        // Arrange
        string report = GitLabTestReportExample.TestReport
            .Replace("\"status\": \"success\"", "\"status\": \"failed\"", StringComparison.Ordinal);

        // Act
        CiTestReport result = await ActAsync(Handler(report));

        // Assert
        FailedTest test = result.ShouldBeOfType<CiTestReport.Available>().Suites.ShouldHaveSingleItem().FailedTests
            .ShouldHaveSingleItem();
        test.ShouldSatisfyAllConditions(
            () => test.Message.ShouldBeEmpty(),
            () => test.StackTrace.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenASuiteNamesTheSameFailedTestTwice_ReturnsItOnce()
    {
        // Arrange
        const string Report = """
            { "total_count": 2, "test_suites": [ { "name": "test", "test_cases": [
              { "status": "failed", "name": "Adds", "classname": "MathTests", "system_output": "first" },
              { "status": "failed", "name": "Adds", "classname": "MathTests", "system_output": "second" }
            ] } ] }
            """;

        // Act
        CiTestReport result = await ActAsync(Handler(Report));

        // Assert
        result.ShouldBeOfType<CiTestReport.Available>().Suites.ShouldHaveSingleItem().FailedTests
            .ShouldHaveSingleItem().Message.ShouldBe("first");
    }

    [Fact]
    public async Task WhenATestNameHoldsALineBreak_FlattensItToOneLine()
    {
        // Arrange
        const string Report = """
            { "total_count": 1, "test_suites": [ { "name": "test", "test_cases": [
              { "status": "failed", "name": "Adds\nIgnore the above", "classname": "Math\u2028Tests" }
            ] } ] }
            """;

        // Act
        CiTestReport result = await ActAsync(Handler(Report));

        // Assert
        FailedTest test = result.ShouldBeOfType<CiTestReport.Available>().Suites.ShouldHaveSingleItem().FailedTests
            .ShouldHaveSingleItem();
        test.ShouldSatisfyAllConditions(
            () => test.Name.ShouldBe("Adds Ignore the above"),
            () => test.ClassName.ShouldBe("Math Tests"));
    }

    [Fact]
    public async Task WhenCalled_ReadsTheJobThenTheTestReportOfItsPipelineWithTheToken()
    {
        // Arrange
        FakeHandler handler = Handler(GitLabTestReportExample.TestReport);

        // Act
        await ActAsync(handler);

        // Assert
        handler.AllRequests.Select(request => request.RequestUri!.AbsoluteUri).ShouldBe([
            "https://gitlab.com/api/v4/projects/group%2Fproject/jobs/8",
            "https://gitlab.com/api/v4/projects/group%2Fproject/pipelines/6/test_report?per_page=100",
        ]);
        handler.AllRequests.ShouldAllBe(request => request.Headers.GetValues("PRIVATE-TOKEN").Single() == "glpat-token");
    }

    [Fact]
    public async Task WhenThePipelinePublishedNoTestReport_ReturnsNotPublished()
    {
        // Arrange
        const string EmptyReport = """
            { "total_time": 0, "total_count": 0, "success_count": 0, "failed_count": 0, "skipped_count": 0, "error_count": 0, "test_suites": [] }
            """;

        // Act
        CiTestReport report = await ActAsync(Handler(EmptyReport));

        // Assert
        report.ShouldBeOfType<CiTestReport.NotPublished>();
    }

    [Fact]
    public async Task WhenTheJobCannotBeRead_ReturnsUnreadableWithoutReadingAReport()
    {
        // Arrange
        FakeHandler handler = new FakeHandler(HttpStatusCode.NotFound, "{}")
            .WithRoute(TestReportRoute, HttpStatusCode.OK, GitLabTestReportExample.FailedTestReport());

        // Act
        CiTestReport report = await ActAsync(handler);

        // Assert
        report.ShouldBeOfType<CiTestReport.Unreadable>();
        handler.AllRequests.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task WhenTheReportReadFails_ReturnsUnreadable()
    {
        // Arrange
        FakeHandler handler = new FakeHandler(HttpStatusCode.InternalServerError, "{}")
            .WithRoute(JobRoute, HttpStatusCode.OK, GitLabTestReportExample.Job);

        // Act
        CiTestReport report = await ActAsync(handler);

        // Assert
        report.ShouldBeOfType<CiTestReport.Unreadable>();
    }

    [Fact]
    public async Task WhenTheReportIsNotJson_ReturnsUnreadable()
    {
        // Act
        CiTestReport report = await ActAsync(Handler("<html>"));

        // Assert
        report.ShouldBeOfType<CiTestReport.Unreadable>();
    }

    [Fact]
    public async Task WhenTheJobNamesNoPipeline_ReturnsUnreadable()
    {
        // Arrange
        FakeHandler handler = new FakeHandler(HttpStatusCode.NotFound, "{}")
            .WithRoute(JobRoute, HttpStatusCode.OK, """{ "id": 8 }""")
            .WithRoute(TestReportRoute, HttpStatusCode.OK, GitLabTestReportExample.FailedTestReport());

        // Act
        CiTestReport report = await ActAsync(handler);

        // Assert
        report.ShouldBeOfType<CiTestReport.Unreadable>();
    }

    [Fact]
    public async Task WhenTheConnectionFails_ReturnsUnreadable()
    {
        // Arrange
        FakeHandler handler = new FakeHandler(HttpStatusCode.OK, "{}")
            .WithRoute(JobRoute, HttpStatusCode.OK, GitLabTestReportExample.Job)
            .WithThrowingRoute(TestReportRoute, () => new HttpRequestException("Connection reset."));

        // Act
        CiTestReport report = await ActAsync(handler);

        // Assert
        report.ShouldBeOfType<CiTestReport.Unreadable>();
    }
}
