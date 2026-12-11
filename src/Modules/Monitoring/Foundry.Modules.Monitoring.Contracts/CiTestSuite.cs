namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>A test suite of a pipeline's test report, named after the job that published it.</summary>
public sealed record CiTestSuite(string Name, IReadOnlyList<FailedTest> FailedTests);
