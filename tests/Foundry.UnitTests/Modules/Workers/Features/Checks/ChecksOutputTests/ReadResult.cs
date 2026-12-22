using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.Checks;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Checks.ChecksOutputTests;

public sealed class ReadResult
{
    private const string Stamp = "2026-12-22T01:00:00.000000001Z ";

    public static TheoryData<string, ChecksRunResult> ResultLines => new()
    {
        { "FOUNDRY_CHECKS_RESULT exit 0", new ChecksRunResult.Passed() },
        { "FOUNDRY_CHECKS_RESULT exit 1", new ChecksRunResult.Failed(1) },
        { "FOUNDRY_CHECKS_RESULT exit 124", new ChecksRunResult.Failed(124) },
        { "FOUNDRY_CHECKS_RESULT exit 127", new ChecksRunResult.CouldNotRun(ChecksRunFault.CommandNotFound) },
        { "FOUNDRY_CHECKS_RESULT missing_script", new ChecksRunResult.NoChecksScript() },
        { "FOUNDRY_CHECKS_RESULT setup_failed clone_failed", new ChecksRunResult.CouldNotRun(ChecksRunFault.SetupFailed) },
        { "FOUNDRY_CHECKS_RESULT daemon_failed exit 1", new ChecksRunResult.CouldNotRun(ChecksRunFault.DaemonFailed) },
        { "FOUNDRY_CHECKS_RESULT daemon_failed exit 0", new ChecksRunResult.CouldNotRun(ChecksRunFault.NoResult) },
        { "FOUNDRY_CHECKS_RESULT exit -1", new ChecksRunResult.CouldNotRun(ChecksRunFault.NoResult) },
        { "FOUNDRY_CHECKS_RESULT passed", new ChecksRunResult.CouldNotRun(ChecksRunFault.NoResult) },
    };

    [Theory]
    [MemberData(nameof(ResultLines))]
    public void TheResultLineDecidesTheResult(string line, ChecksRunResult expected)
    {
        // Act
        ChecksRunResult result = ChecksOutput.ReadResult($"{Stamp}Checks: running\n{Stamp}{line}\n");

        // Assert
        result.ShouldBe(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Checks: running\n")]
    public void WithoutAResultLine_TheRunCouldNotRun(string log)
    {
        // Act
        ChecksRunResult result = ChecksOutput.ReadResult(log);

        // Assert
        result.ShouldBe(new ChecksRunResult.CouldNotRun(ChecksRunFault.NoResult));
    }

    [Fact]
    public void WithTwoResultLines_TheRunCouldNotRun()
    {
        // Act
        ChecksRunResult result = ChecksOutput.ReadResult("FOUNDRY_CHECKS_RESULT exit 0\nFOUNDRY_CHECKS_RESULT exit 1\n");

        // Assert
        result.ShouldBe(new ChecksRunResult.CouldNotRun(ChecksRunFault.NoResult));
    }
}
