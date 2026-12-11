namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.GitLabHttpClientTests;

/// <summary>
/// Example responses from GitLab's API documentation. <see cref="Job"/> is the "Retrieve a job by job ID" example
/// from https://docs.gitlab.com/api/jobs/ and <see cref="TestReport"/> the "Retrieve a test report for a pipeline"
/// example from https://docs.gitlab.com/api/pipelines/, both verbatim. The published test report holds only a passing
/// test case, so <see cref="FailedTestReport"/> takes that example and gives its case the status <c>failed</c>, a
/// system output and a stack trace; the status values are the <c>STATUS_*</c> constants of
/// <c>Gitlab::Ci::Reports::TestCase</c> (lib/gitlab/ci/reports/test_case.rb in gitlab-org/gitlab).
/// </summary>
internal static class GitLabTestReportExample
{
    internal const long JobId = 8;

    internal const long PipelineId = 6;

    internal const string Job = """
        {
          "commit": {
            "author_email": "admin@example.com",
            "author_name": "Administrator",
            "created_at": "2015-12-24T16:51:14.000+01:00",
            "id": "0ff3ae198f8601a285adcf5c0fff204ee6fba5fd",
            "message": "Test the CI integration.",
            "short_id": "0ff3ae19",
            "title": "Test the CI integration."
          },
          "coverage": null,
          "archived": false,
          "source": "push",
          "allow_failure": false,
          "created_at": "2015-12-24T15:51:21.880Z",
          "started_at": "2015-12-24T17:54:30.733Z",
          "finished_at": "2015-12-24T17:54:31.198Z",
          "erased_at": null,
          "duration": 0.465,
          "queued_duration": 0.010,
          "artifacts_expire_at": "2016-01-23T17:54:31.198Z",
          "tag_list": [
              "docker runner", "macos-10.15"
            ],
          "id": 8,
          "name": "rubocop",
          "pipeline": {
            "id": 6,
            "project_id": 1,
            "ref": "main",
            "sha": "0ff3ae198f8601a285adcf5c0fff204ee6fba5fd",
            "status": "pending"
          },
          "ref": "main",
          "artifacts": [],
          "runner": null,
          "runner_manager": null,
          "stage": "test",
          "status": "failed",
          "tag": false,
          "web_url": "https://example.com/foo/bar/-/jobs/8",
          "project": {
            "ci_job_token_scope_enabled": false
          },
          "user": {
            "id": 1,
            "name": "Administrator",
            "username": "root",
            "state": "active",
            "avatar_url": "http://www.gravatar.com/avatar/e64c7d89f26bd1972efa854d13d7dd61?s=80&d=identicon",
            "web_url": "http://gitlab.dev/root",
            "created_at": "2015-12-21T13:14:24.077Z",
            "bio": null,
            "location": null,
            "public_email": "",
            "linkedin": "",
            "twitter": "",
            "website_url": "",
            "organization": ""
          }
        }
        """;

    internal const string TestReport = """
        {
          "total_time": 5,
          "total_count": 1,
          "success_count": 1,
          "failed_count": 0,
          "skipped_count": 0,
          "error_count": 0,
          "test_suites": [
            {
              "name": "Secure",
              "total_time": 5,
              "total_count": 1,
              "success_count": 1,
              "failed_count": 0,
              "skipped_count": 0,
              "error_count": 0,
              "test_cases": [
                {
                  "status": "success",
                  "name": "Security Reports can create an auto-remediation MR",
                  "classname": "vulnerability_management_spec",
                  "execution_time": 5,
                  "system_output": null,
                  "stack_trace": null
                }
              ]
            }
          ]
        }
        """;

    internal static string FailedTestReport(string status = "failed") => TestReport
        .Replace("\"status\": \"success\"", $"\"status\": \"{status}\"", StringComparison.Ordinal)
        .Replace(
            "\"system_output\": null",
            "\"system_output\": \"Expected: true\\nActual: false\"",
            StringComparison.Ordinal)
        .Replace(
            "\"stack_trace\": null",
            "\"stack_trace\": \"at vulnerability_management_spec.rb:12\\nat vulnerability_management_spec.rb:40\"",
            StringComparison.Ordinal);
}
