using Foundry.Modules.Credentials.Features.Usage;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Outcome;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.ContainerOutputParserTests;

public sealed class ParseRunResultSummary
{
    private const string SuccessJsonLine =
        """{"type":"result","subtype":"success","is_error":false,"duration_ms":1234,"num_turns":5,"result":"All done.","session_id":"abc","terminal_reason":"stop_reason"}""";

    private const string ErrorJsonLine =
        """{"type":"result","subtype":"error","is_error":true,"duration_ms":300,"num_turns":1,"result":"Usage limit hit.","session_id":"xyz","terminal_reason":"blocking_limit"}""";

    private readonly IContainerOutputParser _sut = new ContainerOutputParser(NullLogger<ContainerOutputParser>.Instance, new PlanUsageWindowReader(), TimeProvider.System);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void WhenNullOrEmptyInput_ReturnsNull(string? log)
    {
        // Arrange (input via theory parameter)

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public void WhenNoJsonLineInLog_ReturnsNull()
    {
        // Arrange
        string log = "Plain text output from the container.";

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public void WhenResultLineExceeds16KB_ReturnsSummary()
    {
        // Arrange
        string oversizedValue = new string('x', 16_400);
        string log = $$$"""{"type":"result","subtype":"success","result":"{{{oversizedValue}}}"}""";

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        result.ShouldNotBeNull().Subtype.ShouldBe("success");
    }

    [Fact]
    public void WhenNormalResultLineIs20KB_ReturnsSummary()
    {
        // Arrange
        string summaryText = new string('s', 20_000);
        string log = $$$"""{"type":"result","subtype":"success","is_error":false,"duration_ms":1234,"num_turns":5,"result":"{{{summaryText}}}"}""";

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        RunResultSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.IsError.ShouldBeFalse(),
            () => summary.NumTurns.ShouldBe(5),
            () => summary.DurationMs.ShouldBe(1234));
    }

    [Fact]
    public void WhenErrorResultLineIs20KB_RunDoesNotSucceed()
    {
        // Arrange
        string padding = new string('e', 20_000);
        string log = $$$"""{"type":"result","subtype":"error","is_error":true,"duration_ms":300,"num_turns":1,"result":"Failed: {{{padding}}}"}""";
        WorkerStatus exitedCleanly = new(IsRunning: false, ExitCode: 0, FinishedAt: DateTimeOffset.UnixEpoch);

        // Act
        RunResultSummary? summary = _sut.ParseRunResultSummary(log);

        // Assert
        RunFailureClassifier.Succeeded(exitedCleanly, summary).ShouldBeFalse();
    }

    [Fact]
    public void WhenErrorJsonLine_ReturnsIsErrorTrue()
    {
        // Arrange
        string log = ErrorJsonLine;

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        RunResultSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.IsError.ShouldBeTrue(),
            () => summary.Subtype.ShouldBe("error"),
            () => summary.ResultText.ShouldBe("Usage limit hit."),
            () => summary.NumTurns.ShouldBe(1),
            () => summary.DurationMs.ShouldBe(300));
    }

    [Fact]
    public void WhenJsonHasModelUsage_ParsesAllTokenBuckets()
    {
        // Arrange
        string log =
            """{"type":"result","subtype":"success","is_error":false,"duration_ms":2000,"num_turns":3,"result":"Done.","usage":{"input_tokens":1,"output_tokens":2},"modelUsage":{"claude-opus-5-5":{"inputTokens":500,"outputTokens":250,"cacheReadInputTokens":10000,"cacheCreationInputTokens":2000,"costUSD":0.1}}}""";

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        RunResultSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.InputTokens.ShouldBe(500),
            () => summary.CacheReadInputTokens.ShouldBe(10000),
            () => summary.CacheCreationInputTokens.ShouldBe(2000),
            () => summary.OutputTokens.ShouldBe(250),
            () => summary.Tokens.BillableInputTokens.ShouldBe(12500L));
    }

    [Fact]
    public void WhenModelUsageHasSeveralModels_SumsTokensAcrossModels()
    {
        // Arrange — a Haiku side-call alongside the main model
        string log =
            """{"type":"result","subtype":"success","is_error":false,"duration_ms":2000,"num_turns":3,"result":"Done.","modelUsage":{"claude-opus-5-5":{"inputTokens":40,"outputTokens":700,"cacheReadInputTokens":1000000,"cacheCreationInputTokens":50000},"claude-haiku-5-5":{"inputTokens":6,"outputTokens":14,"cacheReadInputTokens":18829,"cacheCreationInputTokens":1565}}}""";

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        RunResultSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.InputTokens.ShouldBe(46),
            () => summary.CacheReadInputTokens.ShouldBe(1_018_829),
            () => summary.CacheCreationInputTokens.ShouldBe(51_565),
            () => summary.OutputTokens.ShouldBe(714),
            () => summary.Tokens.BillableInputTokens.ShouldBe(1_070_440L));
    }

    [Fact]
    public void WhenModelUsageAbsent_TokenFieldsAreNullAndCostIsParsed()
    {
        // Arrange — usage alone is not trusted: its subagent coverage is unverified
        string log =
            """{"type":"result","subtype":"success","is_error":false,"duration_ms":2000,"num_turns":3,"result":"Done.","total_cost_usd":0.72937,"usage":{"input_tokens":500,"output_tokens":250}}""";

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        RunResultSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.TotalCostUsd.ShouldBe(0.72937m),
            () => summary.InputTokens.ShouldBeNull(),
            () => summary.CacheReadInputTokens.ShouldBeNull(),
            () => summary.CacheCreationInputTokens.ShouldBeNull(),
            () => summary.OutputTokens.ShouldBeNull(),
            () => summary.Tokens.BillableInputTokens.ShouldBeNull());
    }

    [Fact]
    public void WhenJsonHasTotalCostUsd_ParsesCost()
    {
        // Arrange
        string log =
            """{"type":"result","subtype":"success","is_error":false,"duration_ms":1000,"num_turns":2,"result":"Done.","total_cost_usd":0.0042}""";

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        RunResultSummary summary = result.ShouldNotBeNull();
        summary.TotalCostUsd.ShouldBe(0.0042m);
    }

    [Fact]
    public void WhenOptionalFieldsAbsent_NullableFieldsAreNull()
    {
        // Arrange — minimal JSON with only required fields
        string log =
            """{"type":"result","subtype":"success","is_error":false,"duration_ms":500,"num_turns":1,"result":"Minimal."}""";

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        RunResultSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.TotalCostUsd.ShouldBeNull(),
            () => summary.InputTokens.ShouldBeNull(),
            () => summary.OutputTokens.ShouldBeNull());
    }

    [Fact]
    public void WhenLogExceeds64KB_TruncatesAndStillParsesLastJsonLine()
    {
        // Arrange
        string padding = new string('x', 70_000) + "\n";
        string log = padding + SuccessJsonLine;

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        RunResultSummary summary = result.ShouldNotBeNull();
        summary.ResultText.ShouldBe("All done.");
    }

    [Fact]
    public void WhenMalformedJson_ReturnsNull()
    {
        // Arrange
        string log = "{not valid json at all";

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public void WhenSuccessJsonLine_ReturnsPopulatedSummary()
    {
        // Arrange
        string log = SuccessJsonLine;

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        result.ShouldNotBeNull();
        result.ShouldSatisfyAllConditions(
            () => result.ResultText.ShouldBe("All done."),
            () => result.Subtype.ShouldBe("success"),
            () => result.IsError.ShouldBeFalse(),
            () => result.DurationMs.ShouldBe(1234),
            () => result.NumTurns.ShouldBe(5));
    }

    [Fact]
    public void WhenJsonLineHasDockerTimestampPrefix_StillExtractsRunResultSummary()
    {
        // Arrange — realistic multi-line output with RFC3339Nano Docker timestamps
        string log = """
            2026-06-29T21:24:01.000000000Z Starting claude...
            2026-06-29T21:24:02.123456789Z Cloning repository...
            2026-06-29T21:24:03.987654321Z Running task...
            2026-06-29T21:24:05.123456789Z {"type":"result","subtype":"success","is_error":false,"duration_ms":4123,"num_turns":7,"result":"Task completed successfully.","session_id":"abc","terminal_reason":"stop_reason","total_cost_usd":0.0123,"modelUsage":{"claude-opus-5-5":{"inputTokens":1000,"outputTokens":500,"cacheReadInputTokens":0,"cacheCreationInputTokens":0}}}
            """;

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        RunResultSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.ResultText.ShouldBe("Task completed successfully."),
            () => summary.Subtype.ShouldBe("success"),
            () => summary.IsError.ShouldBeFalse(),
            () => summary.DurationMs.ShouldBe(4123),
            () => summary.NumTurns.ShouldBe(7),
            () => summary.TotalCostUsd.ShouldBe(0.0123m),
            () => summary.InputTokens.ShouldBe(1000),
            () => summary.OutputTokens.ShouldBe(500));
    }

    [Fact]
    public void WhenIsErrorTrueWithSuccessSubtype_SubtypeIsNormalizedToNull()
    {
        // Arrange — the Claude CLI emits subtype:"success" even when is_error:true; this
        // fixture reproduces that exact payload.
        string log =
            """{"type":"result","subtype":"success","is_error":true,"duration_ms":800,"num_turns":4,"result":"An error occurred."}""";

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        RunResultSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.IsError.ShouldBeTrue(),
            () => summary.Subtype.ShouldBeNull());
    }

    [Fact]
    public void WhenMixedTimestampedAndPlainLines_StillExtractsRunResultSummary()
    {
        // Arrange — lines without timestamps (e.g. persisted output before timestamps were enabled)
        // mixed with a timestamped final JSON line
        string log = """
            Plain log line without timestamp
            Another plain line
            2026-06-29T21:24:05.000000000Z {"type":"result","subtype":"error","is_error":true,"duration_ms":300,"num_turns":1,"result":"Usage limit hit.","session_id":"xyz","terminal_reason":"blocking_limit"}
            """;

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        RunResultSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.IsError.ShouldBeTrue(),
            () => summary.Subtype.ShouldBe("error"),
            () => summary.ResultText.ShouldBe("Usage limit hit."),
            () => summary.NumTurns.ShouldBe(1),
            () => summary.DurationMs.ShouldBe(300));
    }

    [Fact]
    public void WhenRecordedStreamJsonRun_MapsResultEventExactly()
    {
        // Arrange — real CLI 2.1.314 result event (superset of the json result: adds model_usage_since_last_result)
        string log = StreamJsonFixtures.RecordedRun;

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        RunResultSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.Subtype.ShouldBe("success"),
            () => summary.IsError.ShouldBeFalse(),
            () => summary.DurationMs.ShouldBe(10_643),
            () => summary.NumTurns.ShouldBe(4),
            () => summary.TotalCostUsd.ShouldBe(0.1613702m),
            () => summary.InputTokens.ShouldBe(10),
            () => summary.CacheReadInputTokens.ShouldBe(58_431),
            () => summary.CacheCreationInputTokens.ShouldBe(22_112),
            () => summary.OutputTokens.ShouldBe(714),
            () => summary.Tokens.BillableInputTokens.ShouldBe(80_553L),
            () => summary.ResultText.ShouldNotBeNull().ShouldEndWith("DONE"));
    }

    [Fact]
    public void WhenRecordedResultLineAlone_MapsSameAsWithinStream()
    {
        // Arrange — the result event alone is shaped like today's single --output-format json object
        string log = StreamJsonFixtures.RecordedResultLine;

        // Act
        RunResultSummary? alone = _sut.ParseRunResultSummary(log);
        RunResultSummary? inStream = _sut.ParseRunResultSummary(StreamJsonFixtures.RecordedRun);

        // Assert
        alone.ShouldNotBeNull().NumTurns.ShouldBe(inStream.ShouldNotBeNull().NumTurns);
        alone.ResultText.ShouldBe(inStream.ResultText);
        alone.TotalCostUsd.ShouldBe(inStream.TotalCostUsd);
    }

    [Fact]
    public void WhenTwoResultEvents_TextFromLastAndDurationAndTurnsSummed()
    {
        // Arrange
        string log = """
            {"type":"result","subtype":"success","is_error":false,"duration_ms":100,"num_turns":2,"result":"First."}
            {"type":"system","subtype":"task_notification","task_id":"t1","status":"completed"}
            {"type":"result","subtype":"success","is_error":false,"duration_ms":900,"num_turns":7,"result":"Second."}
            {"type":"system","subtype":"hook_response","outcome":"success"}
            """;

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        RunResultSummary summary = result.ShouldNotBeNull();
        summary.ShouldSatisfyAllConditions(
            () => summary.NumTurns.ShouldBe(9),
            () => summary.ResultText.ShouldBe("Second."),
            () => summary.DurationMs.ShouldBe(1000));
    }

    [Fact]
    public void WhenNoResultEventAmongJsonLines_ReturnsNull()
    {
        // Arrange
        string log = """
            {"type":"system","subtype":"init","model":"claude-opus-5-5"}
            {"type":"assistant","message":{"content":[{"type":"text","text":"working"}]}}
            """;

        // Act
        RunResultSummary? result = _sut.ParseRunResultSummary(log);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public void WhenResultEventsShareANonEmptyUuid_DurationAndTurnsCountTheEventOnce()
    {
        // Arrange
        string log = """
            {"type":"result","uuid":"u1","duration_ms":100,"num_turns":2,"result":"A"}
            {"type":"result","uuid":"u2","duration_ms":10,"num_turns":1,"result":"B"}
            {"type":"result","uuid":"u1","duration_ms":100,"num_turns":2,"result":"A"}
            """;

        // Act
        RunResultSummary summary = _sut.ParseRunResultSummary(log).ShouldNotBeNull();

        // Assert
        summary.ShouldSatisfyAllConditions(
            () => summary.DurationMs.ShouldBe(110),
            () => summary.NumTurns.ShouldBe(3));
    }

    [Fact]
    public void WhenResultEventsHaveNoOrEmptyUuid_EachIsCounted()
    {
        // Arrange
        string log = """
            {"type":"result","duration_ms":100,"num_turns":2}
            {"type":"result","uuid":"","duration_ms":100,"num_turns":2}
            {"type":"result","duration_ms":100,"num_turns":2}
            """;

        // Act
        RunResultSummary summary = _sut.ParseRunResultSummary(log).ShouldNotBeNull();

        // Assert
        summary.ShouldSatisfyAllConditions(
            () => summary.DurationMs.ShouldBe(300),
            () => summary.NumTurns.ShouldBe(6));
    }

    [Fact]
    public void WhenTheSumsExceedTheFieldRange_TheFieldMaximumIsStored()
    {
        // Arrange
        string log = $$"""
            {"type":"result","duration_ms":{{long.MaxValue}},"num_turns":{{int.MaxValue}}}
            {"type":"result","duration_ms":5,"num_turns":5}
            """;

        // Act
        RunResultSummary summary = _sut.ParseRunResultSummary(log).ShouldNotBeNull();

        // Assert
        summary.ShouldSatisfyAllConditions(
            () => summary.DurationMs.ShouldBe(long.MaxValue),
            () => summary.NumTurns.ShouldBe(int.MaxValue));
    }

    [Fact]
    public void WhenALaterEventReportsZeroCost_CostAndTokensComeTogetherFromTheNewestNonZeroEvent()
    {
        // Arrange
        string log = """
            {"type":"result","total_cost_usd":0.5,"modelUsage":{"m":{"inputTokens":10,"outputTokens":20,"cacheReadInputTokens":30,"cacheCreationInputTokens":40}}}
            {"type":"result","total_cost_usd":1.5,"modelUsage":{"m":{"inputTokens":11,"outputTokens":21,"cacheReadInputTokens":31,"cacheCreationInputTokens":41}}}
            {"type":"result","total_cost_usd":0,"modelUsage":{"m":{"inputTokens":1,"outputTokens":2,"cacheReadInputTokens":3,"cacheCreationInputTokens":4}},"result":"Last"}
            """;

        // Act
        RunResultSummary summary = _sut.ParseRunResultSummary(log).ShouldNotBeNull();

        // Assert
        summary.ShouldSatisfyAllConditions(
            () => summary.TotalCostUsd.ShouldBe(1.5m),
            () => summary.InputTokens.ShouldBe(11),
            () => summary.OutputTokens.ShouldBe(21),
            () => summary.ResultText.ShouldBe("Last"));
    }

    [Fact]
    public void WhenEveryEventReportsZeroCost_CostAndTokensComeFromTheLastEvent()
    {
        // Arrange
        string log = """
            {"type":"result","total_cost_usd":0,"modelUsage":{"m":{"inputTokens":10,"outputTokens":20}}}
            {"type":"result","total_cost_usd":0,"modelUsage":{"m":{"inputTokens":1,"outputTokens":2}}}
            """;

        // Act
        RunResultSummary summary = _sut.ParseRunResultSummary(log).ShouldNotBeNull();

        // Assert
        summary.ShouldSatisfyAllConditions(
            () => summary.TotalCostUsd.ShouldBe(0m),
            () => summary.InputTokens.ShouldBe(1),
            () => summary.OutputTokens.ShouldBe(2));
    }

    [Fact]
    public void WhenResultEventsCarryADockerTimestampPrefix_TheyAreSummed()
    {
        // Arrange
        string log = """
            2026-06-29T21:24:05.123456789Z {"type":"result","duration_ms":100,"num_turns":2}
            2026-06-29T21:25:05.123456789Z {"type":"result","duration_ms":50,"num_turns":1}
            """;

        // Act
        RunResultSummary summary = _sut.ParseRunResultSummary(log).ShouldNotBeNull();

        // Assert
        summary.ShouldSatisfyAllConditions(
            () => summary.DurationMs.ShouldBe(150),
            () => summary.NumTurns.ShouldBe(3));
    }
}
