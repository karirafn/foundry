namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// The JUnit test report of the pipeline behind a revision's failing checks, read from the provider at dispatch.
/// </summary>
public abstract record CiTestReport
{
    private CiTestReport()
    {
    }

    /// <summary>The report's test suites, each with only the test cases that failed or errored.</summary>
    public sealed record Available(IReadOnlyList<CiTestSuite> Suites) : CiTestReport
    {
        /// <summary>
        /// The failed tests of the suite named <paramref name="jobName"/>; empty when no suite has that name.
        /// The provider names a pipeline's suite after the job that published it.
        /// </summary>
        public IReadOnlyList<FailedTest> FailedTestsOf(string jobName) => SuiteOf(jobName)?.FailedTests ?? [];

        /// <summary>The suite named <paramref name="jobName"/> when it holds no test case; otherwise null.</summary>
        public CiTestSuite? EmptySuiteOf(string jobName) => SuiteOf(jobName) is { HoldsNoTestCases: true } suite ? suite : null;

        // A report can name two suites alike; the first one is the job's.
        private CiTestSuite? SuiteOf(string jobName) =>
            Suites.FirstOrDefault(suite => string.Equals(suite.Name, jobName, StringComparison.Ordinal));
    }

    /// <summary>The pipeline published no test report.</summary>
    public sealed record NotPublished : CiTestReport;

    /// <summary>The report could not be read (an HTTP failure or an unparsable answer).</summary>
    public sealed record Unreadable(string Reason) : CiTestReport;

    /// <summary>
    /// The provider has no pipeline test report, or no failing check is a CI job of the repository.
    /// </summary>
    public sealed record NotApplicable : CiTestReport;
}
