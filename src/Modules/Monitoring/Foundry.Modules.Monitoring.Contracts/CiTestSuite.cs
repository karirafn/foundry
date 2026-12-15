namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// A test suite of a pipeline's test report, named after the job that published it. <see cref="TotalCount"/> counts
/// every test case the suite holds, passed ones included; <see cref="SuiteError"/> is the provider's reason the suite
/// could not be parsed, or null.
/// </summary>
public sealed record CiTestSuite(string Name, IReadOnlyList<FailedTest> FailedTests, int TotalCount, string? SuiteError)
{
    /// <summary>
    /// The suite holds no test case, as when a job publishes a file the provider cannot parse as JUnit.
    /// </summary>
    public bool HoldsNoTestCases => TotalCount == 0;
}
