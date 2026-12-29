using Foundry.Modules.Workers.Features.Outcome;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.EntrypointEndLineParserTests;

public sealed class Found
{
    // The line workers/entrypoint.sh prints from its EXIT trap (on_exit).
    private const string Line = "FOUNDRY_ENTRYPOINT_END status=255";

    [Fact]
    public void WhenTheLogEndsWithTheLine_IsTrue()
    {
        // Act / Assert
        EntrypointEndLineParser.Found($"cloning...\n{Line}\n").ShouldBeTrue();
    }

    [Fact]
    public void WhenTheLineCarriesADockerTimestamp_IsTrue()
    {
        // Act / Assert
        EntrypointEndLineParser.Found($"noise\r\n2026-12-03T14:00:00.123456789Z {Line}\r\n").ShouldBeTrue();
    }

    [Fact]
    public void WhenTheMarkerIsNotAtTheStartOfALine_IsFalse()
    {
        // Act / Assert
        EntrypointEndLineParser.Found($"2026-12-03T14:00:00.123456789Z echo {Line}\n").ShouldBeFalse();
    }

    [Theory]
    [InlineData("FOUNDRY_ENTRYPOINT_END status=\n")]
    [InlineData("FOUNDRY_ENTRYPOINT_END status=?\n")]
    [InlineData("FOUNDRY_ENTRYPOINT_END\n")]
    public void WhenTheStatusIsNotANumber_IsFalse(string log)
    {
        // Act / Assert
        EntrypointEndLineParser.Found(log).ShouldBeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2026-12-03T14:00:00.123456789Z {\"type\":\"system\",\"subtype\":\"init\"}\n")]
    public void WhenTheLogHasNoLine_IsFalse(string? log)
    {
        // Act / Assert
        EntrypointEndLineParser.Found(log).ShouldBeFalse();
    }
}
