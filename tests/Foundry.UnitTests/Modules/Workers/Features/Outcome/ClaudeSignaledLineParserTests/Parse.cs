using Foundry.Modules.Workers.Features.Outcome;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.ClaudeSignaledLineParserTests;

public sealed class Parse
{
    // The format workers/entrypoint.sh prints (report_claude_signaled).
    private const string Line =
        "FOUNDRY_CLAUDE_SIGNALED signal=15 status=143 pids_current=12 pids_peak=80 pids_max=4096 pids_refused=0 "
        + "mem_current=1048576 mem_peak=2097152 mem_max=max oom_kill=0";

    [Fact]
    public void WhenTheLogHoldsOneWellFormedLine_ReturnsItsSignalAndOomKillCount()
    {
        // Act
        ClaudeSignaled? marker = ClaudeSignaledLineParser.Parse($"noise\n{Line}\nmore noise\n");

        // Assert
        marker.ShouldBe(new ClaudeSignaled(15, 0));
    }

    [Fact]
    public void WhenTheLineCarriesADockerTimestamp_ReadsPastIt()
    {
        // Act
        ClaudeSignaled? marker = ClaudeSignaledLineParser.Parse($"2026-12-03T14:00:00.123456789Z {Line}\r\n");

        // Assert
        marker.ShouldBe(new ClaudeSignaled(15, 0));
    }

    [Fact]
    public void WhenTheLogHoldsSeveralLines_TheLastDecides()
    {
        // Arrange — the initial run and the claude -c resume were both killed
        string log = $"{Line}\nresuming\n"
            + "FOUNDRY_CLAUDE_SIGNALED signal=9 status=137 pids_current=? pids_peak=? pids_max=? pids_refused=? "
            + "mem_current=? mem_peak=? mem_max=? oom_kill=3\n";

        // Act
        ClaudeSignaled? marker = ClaudeSignaledLineParser.Parse(log);

        // Assert
        marker.ShouldBe(new ClaudeSignaled(9, 3));
    }

    [Fact]
    public void WhenTheLastLineIsMalformed_TheLastWellFormedLineDecides()
    {
        // Arrange
        string log = $"{Line}\nFOUNDRY_CLAUDE_SIGNALED signal=9 status=137 oom_kill=?\n";

        // Act
        ClaudeSignaled? marker = ClaudeSignaledLineParser.Parse(log);

        // Assert
        marker.ShouldBe(new ClaudeSignaled(15, 0));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Worker role: implement\n{\"type\":\"result\",\"is_error\":false}\n")]
    public void WhenThereIsNoLine_ReturnsNull(string? log)
    {
        ClaudeSignaledLineParser.Parse(log).ShouldBeNull();
    }

    [Fact]
    public void WhenTheLineIsQuotedMidLine_ReturnsNull()
    {
        ClaudeSignaledLineParser.Parse($"echo {Line}\n").ShouldBeNull();
    }

    [Theory]
    [InlineData("FOUNDRY_CLAUDE_SIGNALED status=143 oom_kill=0")]
    [InlineData("FOUNDRY_CLAUDE_SIGNALED signal=15 status=143 mem_max=max")]
    [InlineData("FOUNDRY_CLAUDE_SIGNALED signal=15 status=143 oom_kill=?")]
    [InlineData("FOUNDRY_CLAUDE_SIGNALED signal=x status=143 oom_kill=0")]
    [InlineData("FOUNDRY_CLAUDE_SIGNALED signal=15 status=143 oom_kill=0x")]
    [InlineData("FOUNDRY_CLAUDE_SIGNALED signal=99999999999 status=143 oom_kill=0")]
    public void WhenTheLineIsMalformed_ReturnsNull(string line)
    {
        ClaudeSignaledLineParser.Parse(line + "\n").ShouldBeNull();
    }
}
