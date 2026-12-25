using System.Text;

using Foundry.Modules.Workers.Features.Checks;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Checks.ChecksOutputTests;

public sealed class Tail
{
    [Fact]
    public void KeepsTheOutputWithoutTimestampsOrTheResultLine()
    {
        // Act
        string tail = ChecksOutput.Tail(
            "2026-12-22T01:00:00.000000001Z not ok 41\n2026-12-22T01:00:01.000000001Z FOUNDRY_CHECKS_RESULT exit 1\n",
            []);

        // Assert
        tail.ShouldBe("not ok 41");
    }

    [Fact]
    public void RedactsTheGivenSecretsAndKnownTokenFormats()
    {
        // Arrange
        string providerToken = string.Concat("ghp", "_", new string('a', 36));

        // Act
        string tail = ChecksOutput.Tail($"password=run-source-token\ntoken {providerToken}\n", ["run-source-token"]);

        // Assert
        tail.ShouldSatisfyAllConditions(
            () => tail.ShouldNotContain("run-source-token"),
            () => tail.ShouldNotContain(providerToken));
    }

    [Fact]
    public void KeepsOnlyTheLast64KiB()
    {
        // Arrange
        string log = new string('x', 70_000) + "\nthe last line\n";

        // Act
        string tail = ChecksOutput.Tail(log, []);

        // Assert
        tail.ShouldSatisfyAllConditions(
            () => Encoding.UTF8.GetByteCount(tail).ShouldBe(ChecksOutput.LogTailMaxBytes),
            () => tail.ShouldEndWith("the last line"));
    }

    [Fact]
    public void ACutInsideAMultiByteCharacterLeavesNoReplacementCharacter()
    {
        // Arrange
        string log = new string('é', 40_000);

        // Act
        string tail = ChecksOutput.Tail(log, []);

        // Assert
        tail.ShouldSatisfyAllConditions(
            () => tail.ShouldNotContain('�'),
            () => Encoding.UTF8.GetByteCount(tail).ShouldBeLessThanOrEqualTo(ChecksOutput.LogTailMaxBytes));
    }
}
