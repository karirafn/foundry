namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// A test a CI job reports as failed, and the assertion message printed with it. A test read from a job log carries
/// no class name or stack trace; one read from a JUnit test report carries both when the report has them.
/// </summary>
public sealed record FailedTest(string Name, string Message, string ClassName = "", string StackTrace = "");
