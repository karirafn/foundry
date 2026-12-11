using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Workers.Features.ContainerSpec;

/// <summary>
/// The log Foundry fetched for a failing CI job at dispatch. <see cref="Name"/> is the failing check's name,
/// <see cref="Text"/> the log's tail, which ends at byte <see cref="Length"/> of the log,
/// <see cref="FailureExcerpt"/> the lines near the log's start that look like failures, and
/// <see cref="FailedTests"/> the tests the log reports as failed.
/// Fetched per dispatch and never persisted, so log text never reaches the stored revision trigger.
/// </summary>
internal sealed record FailingJobLog(
    string Name,
    string Text,
    long Length,
    IReadOnlyList<JobLogLine> FailureExcerpt,
    IReadOnlyList<FailedTest> FailedTests)
{
    /// <summary>
    /// The log with its failed tests taken from <paramref name="testReport"/> when the report names failed tests for
    /// this job: the report's tests are structured and carry stack traces. Otherwise the log's own tests stay.
    /// </summary>
    public FailingJobLog WithTestsFrom(CiTestReport testReport) =>
        testReport is CiTestReport.Available available && available.FailedTestsOf(Name) is { Count: > 0 } reportTests
            ? this with { FailedTests = reportTests }
            : this;
}
