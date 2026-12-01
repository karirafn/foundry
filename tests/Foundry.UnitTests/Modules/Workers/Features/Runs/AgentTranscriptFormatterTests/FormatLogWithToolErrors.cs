using System.Text.Json;

using Foundry.Modules.Workers.Features.Runs;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Runs.AgentTranscriptFormatterTests;

public sealed class FormatLogWithToolErrors
{
    [Fact]
    public void WhenRecordedStreamJsonRun_CountsItsFailedReadAndNoMissingBinary()
    {
        // Arrange
        string log = StreamJsonFixtures.RecordedRun;

        // Act
        FormattedTranscript formatted = AgentTranscriptFormatter.FormatLogWithToolErrors(log);

        // Assert
        formatted.ShouldSatisfyAllConditions(
            () => formatted.ToolErrors.FailedToolCalls.ShouldBe(new Dictionary<string, int> { ["Read"] = 1 }),
            () => formatted.ToolErrors.MissingBinaries.ShouldBeEmpty());
    }

    [Fact]
    public void RendersTheSameTranscriptAsFormatLog()
    {
        // Arrange
        string log = StreamJsonFixtures.RecordedRun;

        // Act
        FormattedTranscript formatted = AgentTranscriptFormatter.FormatLogWithToolErrors(log);

        // Assert
        formatted.Text.ShouldBe(AgentTranscriptFormatter.FormatLog(log));
    }

    [Fact]
    public void WhenBashFailsWithCommandNotFound_RecordsTheBinary()
    {
        // Arrange — the rendered line is the one a real run's transcript showed for the missing python3
        string log = FailedCall("Bash", "python3 -c 'print(1)'", "Exit code 127\n/bin/bash: line 65: python3: command not found");

        // Act
        FormattedTranscript formatted = AgentTranscriptFormatter.FormatLogWithToolErrors(log);

        // Assert
        formatted.ShouldSatisfyAllConditions(
            () => formatted.Text.ShouldContain("✗ Bash failed (0.0s): Exit code 127 /bin/bash: line 65: python3: command not found"),
            () => formatted.ToolErrors.FailedToolCalls.ShouldBe(new Dictionary<string, int> { ["Bash"] = 1 }),
            () => formatted.ToolErrors.MissingBinaries.ShouldBe(new Dictionary<string, int> { ["python3"] = 1 }));
    }

    [Fact]
    public void WhenBashFailsWithAPathNotFound_RecordsTheBasename()
    {
        // Arrange
        string log = FailedCall("Bash", "/usr/bin/foo", "Exit code 127\nsh: 1: /usr/bin/foo: not found");

        // Act
        FormattedTranscript formatted = AgentTranscriptFormatter.FormatLogWithToolErrors(log);

        // Assert
        formatted.ToolErrors.MissingBinaries.ShouldBe(new Dictionary<string, int> { ["foo"] = 1 });
    }

    [Theory]
    [InlineData("Exit code 1\nls: cannot access 'x': No such file or directory")]
    [InlineData("Exit code 22\ncurl: (22) The requested URL returned error: HTTP 404: Not Found")]
    public void WhenBashFailsWithoutANotFoundBinary_RecordsNoMissingBinary(string error)
    {
        // Arrange
        string log = FailedCall("Bash", "run", error);

        // Act
        FormattedTranscript formatted = AgentTranscriptFormatter.FormatLogWithToolErrors(log);

        // Assert
        formatted.ShouldSatisfyAllConditions(
            () => formatted.ToolErrors.FailedToolCalls.ShouldBe(new Dictionary<string, int> { ["Bash"] = 1 }),
            () => formatted.ToolErrors.MissingBinaries.ShouldBeEmpty());
    }

    [Fact]
    public void WhenTheSameBinaryIsMissingInSeveralCalls_CountsEachOccurrence()
    {
        // Arrange
        string log = string.Join(
            '\n',
            FailedCall("Bash", "python3 a.py", "Exit code 127\n/bin/bash: line 1: python3: command not found", "t1"),
            FailedCall("Bash", "python3 b.py && jq .", "Exit code 127\n/bin/bash: line 1: python3: command not found\n/bin/bash: line 1: jq: command not found", "t2"));

        // Act
        FormattedTranscript formatted = AgentTranscriptFormatter.FormatLogWithToolErrors(log);

        // Assert
        formatted.ShouldSatisfyAllConditions(
            () => formatted.ToolErrors.FailedToolCalls.ShouldBe(new Dictionary<string, int> { ["Bash"] = 2 }),
            () => formatted.ToolErrors.MissingBinaries.ShouldBe(new Dictionary<string, int> { ["python3"] = 2, ["jq"] = 1 }));
    }

    [Fact]
    public void WhenANonBashToolFailsWithNotFound_RecordsNoMissingBinary()
    {
        // Arrange
        string log = FailedCall("Skill", "deploy", "deploy: not found");

        // Act
        FormattedTranscript formatted = AgentTranscriptFormatter.FormatLogWithToolErrors(log);

        // Assert
        formatted.ShouldSatisfyAllConditions(
            () => formatted.ToolErrors.FailedToolCalls.ShouldBe(new Dictionary<string, int> { ["Skill"] = 1 }),
            () => formatted.ToolErrors.MissingBinaries.ShouldBeEmpty());
    }

    [Fact]
    public void WhenAFailedResultMatchesNoCall_CountsItUnderTool()
    {
        // Arrange
        string log = Line("user", ToolResult("unknown-id", "Exit code 127\n/bin/bash: line 1: python3: command not found", isError: true));

        // Act
        FormattedTranscript formatted = AgentTranscriptFormatter.FormatLogWithToolErrors(log);

        // Assert
        formatted.ShouldSatisfyAllConditions(
            () => formatted.ToolErrors.FailedToolCalls.ShouldBe(new Dictionary<string, int> { ["tool"] = 1 }),
            () => formatted.ToolErrors.MissingBinaries.ShouldBeEmpty());
    }

    [Fact]
    public void WhenOnlyAssistantTextAndRawLinesMentionAMissingBinary_CountsNothing()
    {
        // Arrange
        string log = string.Join(
            '\n',
            "/bin/bash: line 3: python3: command not found",
            Line("assistant", new Dictionary<string, object> { ["type"] = "text", ["text"] = "python3: command not found, so I will use node." }),
            ToolUse("Bash", "which python3", "t1"),
            Line("user", ToolResult("t1", "python3: command not found", isError: false)));

        // Act
        FormattedTranscript formatted = AgentTranscriptFormatter.FormatLogWithToolErrors(log);

        // Assert
        formatted.ShouldSatisfyAllConditions(
            () => formatted.ToolErrors.FailedToolCalls.ShouldBeEmpty(),
            () => formatted.ToolErrors.MissingBinaries.ShouldBeEmpty());
    }

    [Fact]
    public void WhenTheErrorNamesTheBinaryAfterTheRenderedLength_RecordsNoMissingBinary()
    {
        // Arrange — the rule reads only the error text the transcript keeps
        string log = FailedCall("Bash", "run", $"Exit code 127\n{new string('x', 250)}\n/bin/bash: line 1: python3: command not found");

        // Act
        FormattedTranscript formatted = AgentTranscriptFormatter.FormatLogWithToolErrors(log);

        // Assert
        formatted.ToolErrors.MissingBinaries.ShouldBeEmpty();
    }

    private static string FailedCall(string tool, string command, string error, string id = "t1") =>
        string.Join('\n', ToolUse(tool, command, id), Line("user", ToolResult(id, error, isError: true)));

    private static string ToolUse(string tool, string command, string id) =>
        Line("assistant", new Dictionary<string, object>
        {
            ["type"] = "tool_use",
            ["id"] = id,
            ["name"] = tool,
            ["input"] = new Dictionary<string, string> { ["command"] = command },
        });

    private static Dictionary<string, object> ToolResult(string id, string content, bool isError) => new()
    {
        ["type"] = "tool_result",
        ["tool_use_id"] = id,
        ["content"] = content,
        ["is_error"] = isError,
    };

    private static string Line(string type, Dictionary<string, object> block) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["type"] = type,
            ["message"] = new Dictionary<string, object> { ["content"] = new[] { block } },
            ["timestamp"] = "2026-11-02T17:31:30.100Z",
        });
}
