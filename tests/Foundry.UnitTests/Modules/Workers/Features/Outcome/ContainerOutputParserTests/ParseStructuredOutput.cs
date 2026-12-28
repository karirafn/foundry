using System.Text.Json.Nodes;

using Foundry.Modules.Credentials.Features.Usage;
using Foundry.Modules.Workers.Features.Outcome;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.ContainerOutputParserTests;

public sealed class ParseStructuredOutput
{
    private readonly IContainerOutputParser _sut = new ContainerOutputParser(NullLogger<ContainerOutputParser>.Instance, new PlanUsageWindowReader(), TimeProvider.System);

    [Fact]
    public void WhenTheLastResultEventCarriesStructuredOutput_ReturnsIt()
    {
        // Arrange
        string log = string.Join(
            '\n',
            """{"type":"system","subtype":"init","model":"claude-test"}""",
            """{"type":"assistant","message":{"content":[]}}""",
            """{"type":"result","subtype":"success","is_error":false,"result":"Done","structured_output":{"outcome":"done"}}""");

        // Act
        JsonObject? output = _sut.ParseStructuredOutput(log);

        // Assert
        output.ShouldNotBeNull()["outcome"]!.GetValue<string>().ShouldBe("done");
    }

    [Fact]
    public void WhenSeveralResultEventsExist_ReadsOnlyTheLast()
    {
        // Arrange — a transient-error first run, then the claude -c resume.
        string log = string.Join(
            '\n',
            """{"type":"result","is_error":true,"api_error_status":503,"result":"API Error","structured_output":{"outcome":"needs_input"}}""",
            """{"type":"result","is_error":false,"result":"Done","structured_output":{"outcome":"done"}}""");

        // Act
        JsonObject? output = _sut.ParseStructuredOutput(log);

        // Assert
        output.ShouldNotBeNull()["outcome"]!.GetValue<string>().ShouldBe("done");
    }

    [Fact]
    public void WhenTheLastResultEventHasNoStructuredOutput_ReturnsNull()
    {
        // Arrange — the first run's verdict does not survive a resume that never produced one.
        string log = string.Join(
            '\n',
            """{"type":"result","is_error":false,"result":"First","structured_output":{"outcome":"done"}}""",
            """{"type":"result","subtype":"error_max_turns","is_error":true,"result":"Max turns"}""");

        // Act
        JsonObject? output = _sut.ParseStructuredOutput(log);

        // Assert
        output.ShouldBeNull();
    }

    [Theory]
    [InlineData("""{"type":"result","result":"Done","structured_output":"done"}""")]
    [InlineData("""{"type":"result","result":"Done","structured_output":null}""")]
    [InlineData("""{"type":"result","result":"Done","structured_output":["done"]}""")]
    public void WhenStructuredOutputIsNotAnObject_ReturnsNull(string resultLine)
    {
        // Act
        JsonObject? output = _sut.ParseStructuredOutput(resultLine);

        // Assert
        output.ShouldBeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=boom")]
    public void WhenThereIsNoResultEvent_ReturnsNull(string? log)
    {
        // Act
        JsonObject? output = _sut.ParseStructuredOutput(log);

        // Assert
        output.ShouldBeNull();
    }

    [Fact]
    public void WhenTheResultLineHasADockerTimestamp_ReturnsTheStructuredOutput()
    {
        // Arrange
        string log = """2026-11-06T12:00:00.123456789Z {"type":"result","result":"Done","structured_output":{"outcome":"done"}}""";

        // Act
        JsonObject? output = _sut.ParseStructuredOutput(log);

        // Assert
        output.ShouldNotBeNull().ContainsKey("outcome").ShouldBeTrue();
    }

    [Fact]
    public void WhenTheResultLineIsLongerThanTheSummaryCap_StillReturnsTheStructuredOutput()
    {
        // Arrange — many questions make the result line longer than the 16 KB result-summary cap.
        JsonArray questions = [];

        for (int i = 0; i < 100; i++)
        {
            questions.Add(new JsonObject { ["question"] = $"Question {i}?", ["context"] = new string('x', 200) });
        }

        JsonObject result = new()
        {
            ["type"] = "result",
            ["result"] = "Need input",
            ["structured_output"] = new JsonObject { ["outcome"] = "needs_input", ["questions"] = questions },
        };

        // Act
        JsonObject? output = _sut.ParseStructuredOutput(result.ToJsonString());

        // Assert
        output.ShouldNotBeNull()["questions"].ShouldBeOfType<JsonArray>().Count.ShouldBe(100);
    }

    private const string Done = """{"type":"result","is_error":false,"result":"Done","structured_output":{"outcome":"done"}}""";
    private const string NeedsInput = """{"type":"result","is_error":false,"result":"Blocked","structured_output":{"outcome":"needs_input"}}""";
    private const string VerdictLess = """{"type":"result","subtype":"success","is_error":false,"result":"Background task finished."}""";

    private string? Outcome(params string[] lines) =>
        _sut.ParseStructuredOutput(string.Join('\n', lines))?["outcome"]?.GetValue<string>();

    [Fact]
    public void WhenALaterSuccessfulResultCarriesNoStructuredOutput_ReturnsTheEarlierVerdict()
    {
        // Act
        string? outcome = Outcome(Done, """{"type":"system","subtype":"task_notification"}""", VerdictLess);

        // Assert
        outcome.ShouldBe("done");
    }

    [Fact]
    public void WhenALaterSuccessfulResultCarriesAnUnusableStructuredOutput_ReturnsTheEarlierVerdict()
    {
        // Act
        string? outcome = Outcome(Done, """{"type":"result","is_error":false,"result":"x","structured_output":"done"}""");

        // Assert
        outcome.ShouldBe("done");
    }

    [Fact]
    public void WhenTheLastResultIsAnErrorWithoutStructuredOutput_ReturnsNullWhateverEarlierEventsCarry()
    {
        // Act
        string? outcome = Outcome(Done, """{"type":"result","is_error":true,"result":"API Error"}""");

        // Assert
        outcome.ShouldBeNull();
    }

    [Fact]
    public void WhenTheLastResultIsAnErrorCarryingStructuredOutput_ReturnsNull()
    {
        // Act
        string? outcome = Outcome(Done, """{"type":"result","is_error":true,"result":"API Error","structured_output":{"outcome":"needs_input"}}""");

        // Assert
        outcome.ShouldBeNull();
    }

    [Fact]
    public void WhenTheFirstRunReturnedAVerdictBeforeATransientErrorAndTheResumeReturnsOne_ReturnsTheResumes()
    {
        // Act
        string? outcome = Outcome(
            NeedsInput,
            """{"type":"result","is_error":true,"api_error_status":503,"result":"API Error"}""",
            Done);

        // Assert
        outcome.ShouldBe("done");
    }

    [Fact]
    public void WhenANewerVerdictDiffersFromAnEarlierOne_ReturnsTheNewer()
    {
        // Act
        string? doneThenNeedsInput = Outcome(Done, NeedsInput);
        string? needsInputThenDone = Outcome(NeedsInput, Done);

        // Assert
        (doneThenNeedsInput, needsInputThenDone).ShouldBe(("needs_input", "done"));
    }

    [Fact]
    public void WhenResultEventsCarryADockerTimestampPrefix_SkipsTheVerdictLessOneAndReturnsTheVerdict()
    {
        // Act
        string? outcome = Outcome(
            "2026-06-29T21:24:05.123456789Z " + Done,
            "2026-06-29T21:25:05.123456789Z " + VerdictLess);

        // Assert
        outcome.ShouldBe("done");
    }
}
