namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>A test a CI job log reports as failed, and the assertion message printed with it.</summary>
public sealed record FailedTest(string Name, string Message);
