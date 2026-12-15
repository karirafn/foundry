using System.Text.Json;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;

namespace Foundry.Modules.Monitoring.Infrastructure.GitLab;

internal sealed partial class GitLabHttpClient
{
    // Parametrised test names run past a job name's 255 characters, so a test's name and class keep more.
    private const int MaxTestNameLength = 1024;
    private const int TestSuitesPerPage = 100;

    private static readonly HashSet<string> FailedTestCaseStatuses = new(StringComparer.Ordinal) { "failed", "error" };

    /// <summary>
    /// Reads the JUnit test report of the pipeline CI job <paramref name="jobId"/> ran in: the job
    /// (<c>GET /projects/:id/jobs/:job_id</c>) names its pipeline, whose report
    /// (<c>GET /projects/:id/pipelines/:pipeline_id/test_report</c>) is kept to its failed and errored test cases.
    /// </summary>
    public async Task<CiTestReport> GetJobPipelineTestReportAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        long jobId,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return new CiTestReport.Unreadable(GitLabErrors.InvalidBaseUrl.Message);
        }

        string encodedPath = Uri.EscapeDataString(slug.FullPath);
        try
        {
            GitLabJobPipelineDto? job = await ReadJsonAsync<GitLabJobPipelineDto>(
                new Uri(EnsureTrailingSlash(apiBaseUrl), $"projects/{encodedPath}/jobs/{jobId}"),
                token,
                cancellationToken);
            if (job?.Pipeline?.Id is not long pipelineId)
            {
                return new CiTestReport.Unreadable($"GitLab job {jobId} could not be read or names no pipeline.");
            }

            GitLabTestReportDto? report = await ReadJsonAsync<GitLabTestReportDto>(
                new Uri(
                    EnsureTrailingSlash(apiBaseUrl),
                    $"projects/{encodedPath}/pipelines/{pipelineId}/test_report?per_page={TestSuitesPerPage}"),
                token,
                cancellationToken);
            if (report is null)
            {
                return new CiTestReport.Unreadable($"The test report of GitLab pipeline {pipelineId} could not be read.");
            }

            List<GitLabTestSuiteDto> suites = [.. (report.TestSuites ?? []).OfType<GitLabTestSuiteDto>()];
            return suites.Count == 0
                ? new CiTestReport.NotPublished()
                : new CiTestReport.Available([.. suites.Select(ToSuite)]);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
            || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return new CiTestReport.Unreadable(
                $"The GitLab test report read for job {jobId} could not complete: {ex.GetType().Name}.");
        }
    }

    // A non-success answer is null, so the caller names which read it was.
    private async Task<T?> ReadJsonAsync<T>(Uri requestUri, string token, CancellationToken cancellationToken)
        where T : class
    {
        using HttpRequestMessage request = new(HttpMethod.Get, requestUri);
        AddCommonHeaders(request, token);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        RecordRestHeadroom(response);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        return JsonSerializer.Deserialize<T>(body, JsonOptions);
    }

    // A test case's name and class land on one line of the prompt, so they are flattened; its output and stack trace
    // stay multi-line, as the prompt indents and caps them. Each test is named once per suite, first one kept.
    private static CiTestSuite ToSuite(GitLabTestSuiteDto suite)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<FailedTest> failedTests = [];
        List<GitLabTestCaseDto> testCases = [.. (suite.TestCases ?? []).OfType<GitLabTestCaseDto>()];
        foreach (GitLabTestCaseDto testCase in testCases)
        {
            string name = Sanitize(testCase.Name, MaxTestNameLength);
            if (testCase.Status is null
                || !FailedTestCaseStatuses.Contains(testCase.Status)
                || name.Length == 0
                || !seen.Add(name))
            {
                continue;
            }

            failedTests.Add(new FailedTest(
                name,
                testCase.SystemOutput ?? string.Empty,
                Sanitize(testCase.Classname, MaxTestNameLength),
                testCase.StackTrace ?? string.Empty));
        }

        // A suite without total_count is counted by its cases, so it never reads as empty while it holds some.
        return new CiTestSuite(
            suite.Name ?? string.Empty,
            failedTests,
            suite.TotalCount ?? testCases.Count,
            string.IsNullOrWhiteSpace(suite.SuiteError) ? null : suite.SuiteError);
    }

    private sealed record GitLabJobPipelineDto(GitLabJobPipelineRefDto? Pipeline);

    private sealed record GitLabJobPipelineRefDto(long? Id);

    private sealed record GitLabTestReportDto(IReadOnlyList<GitLabTestSuiteDto?>? TestSuites);

    private sealed record GitLabTestSuiteDto(
        string? Name,
        int? TotalCount,
        string? SuiteError,
        IReadOnlyList<GitLabTestCaseDto?>? TestCases);

    private sealed record GitLabTestCaseDto(
        string? Status,
        string? Name,
        string? Classname,
        string? SystemOutput,
        string? StackTrace);
}
