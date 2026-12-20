using Foundry.Modules.Credentials.Features.Usage;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.Outcome;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.ProbeOutcomeClassifierTests;

public sealed class Classify
{
    private readonly IProbeOutcomeClassifier _sut = new ProbeOutcomeClassifier(
        new ContainerOutputParser(NullLogger<ContainerOutputParser>.Instance, new PlanUsageWindowReader()));

    [Fact]
    public void WhenLogsProduceNormalExit_ReturnsAvailable()
    {
        // Arrange
        string logs = """
            {"type":"result","subtype":"success","is_error":false,"duration_ms":1234,"num_turns":5,"result":"All done.","session_id":"abc","terminal_reason":"stop_reason"}
            """;

        // Act
        ProbeOutcome result = _sut.Classify(logs);

        // Assert
        result.ShouldBeOfType<ProbeOutcome.Available>();
    }

    [Fact]
    public void WhenLogsAreMultiLineStreamJsonProbe_ReturnsAvailable()
    {
        // Arrange — init and assistant events precede the result line, as `claude -p --output-format stream-json --verbose` prints
        string logs = """
            {"type":"system","subtype":"init","model":"claude-opus-5-5","session_id":"abc"}
            {"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"ok"}]},"session_id":"abc"}
            {"type":"result","subtype":"success","is_error":false,"duration_ms":900,"num_turns":1,"result":"ok","session_id":"abc","terminal_reason":"stop_reason"}
            """;

        // Act
        ProbeOutcome result = _sut.Classify(logs);

        // Assert
        result.ShouldBeOfType<ProbeOutcome.Available>();
    }

    [Fact]
    public void WhenLogsArePlainTextOk_ReturnsInfrastructureFailure()
    {
        // Arrange — the CLI prints bare text without --output-format stream-json
        string logs = "ok";

        // Act
        ProbeOutcome result = _sut.Classify(logs);

        // Assert
        result.ShouldBeOfType<ProbeOutcome.InfrastructureFailure>();
    }

    [Fact]
    public void WhenLogsProduceCreditsExhausted_ReturnsCreditsStillBlocked()
    {
        // Arrange
        string logs = """
            {"type":"result","subtype":"error","is_error":true,"duration_ms":200,"num_turns":1,"result":"Usage limit exceeded. No timestamp available.","session_id":"def","terminal_reason":"blocking_limit"}
            """;

        // Act
        ProbeOutcome result = _sut.Classify(logs);

        // Assert
        result.ShouldBeOfType<ProbeOutcome.CreditsStillBlocked>();
    }

    [Fact]
    public void WhenLogsProduceUsageLimited_ReturnsUsageLimitedWithResetsAt()
    {
        // Arrange
        string logs = """
            {"type":"result","subtype":"error","is_error":true,"duration_ms":500,"num_turns":2,"result":"Usage limit reached. Resets at 2026-06-18T15:00:00Z.","session_id":"xyz","terminal_reason":"blocking_limit"}
            """;

        // Act
        ProbeOutcome result = _sut.Classify(logs);

        // Assert
        ProbeOutcome.UsageLimited limited = result.ShouldBeOfType<ProbeOutcome.UsageLimited>();
        limited.ResetsAt.ShouldBe(new DateTimeOffset(2026, 6, 18, 15, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void WhenLogsProduceTurnLimitReached_ReturnsAvailable()
    {
        // Arrange — the API answered every turn, so the account is usable
        string logs = """
            {"type":"result","subtype":"error_max_turns","is_error":true,"num_turns":2}
            """;

        // Act
        ProbeOutcome result = _sut.Classify(logs);

        // Assert
        result.ShouldBeOfType<ProbeOutcome.Available>();
    }

    [Fact]
    public void WhenLogsAreNull_ReturnsInfrastructureFailure()
    {
        // Arrange / Act
        ProbeOutcome result = _sut.Classify(null);

        // Assert
        result.ShouldBeOfType<ProbeOutcome.InfrastructureFailure>();
    }

    [Fact]
    public void WhenLogsAreEmpty_ReturnsInfrastructureFailure()
    {
        // Arrange / Act
        ProbeOutcome result = _sut.Classify(string.Empty);

        // Assert
        result.ShouldBeOfType<ProbeOutcome.InfrastructureFailure>();
    }

    [Fact]
    public void WhenLogsProduceAuthInvalid_ReturnsInfrastructureFailure()
    {
        // Arrange
        string logs = """
            {"type":"result","subtype":"error","is_error":true,"duration_ms":100,"num_turns":1,"result":"Auth failed.","session_id":"abc","api_error_status":401}
            """;

        // Act
        ProbeOutcome result = _sut.Classify(logs);

        // Assert
        result.ShouldBeOfType<ProbeOutcome.InfrastructureFailure>();
    }

    [Fact]
    public void WhenLogsProduceTransientApiError_ReturnsInfrastructureFailure()
    {
        // Arrange
        string logs = """
            {"type":"result","subtype":"error","is_error":true,"duration_ms":100,"num_turns":1,"result":"Server error","session_id":"abc","api_error_status":503}
            """;

        // Act
        ProbeOutcome result = _sut.Classify(logs);

        // Assert
        result.ShouldBeOfType<ProbeOutcome.InfrastructureFailure>();
    }

    [Fact]
    public void WhenLogsProduceNoResultLine_ReturnsInfrastructureFailure()
    {
        // Arrange — plain text with no JSON line
        string logs = "plain text output with no JSON";

        // Act
        ProbeOutcome result = _sut.Classify(logs);

        // Assert
        result.ShouldBeOfType<ProbeOutcome.InfrastructureFailure>();
    }

    [Fact]
    public void WhenLogsProducePackageSourceUnreachable_ReturnsInfrastructureFailure()
    {
        // Arrange
        string logs = "FOUNDRY_BOOTSTRAP_FAILED stage=package-sources detail=the package proxy did not answer";

        // Act
        ProbeOutcome result = _sut.Classify(logs);

        // Assert
        result.ShouldBeOfType<ProbeOutcome.InfrastructureFailure>();
    }

    [Fact]
    public void WhenLogsProducePackageRestoreFailed_ReturnsInfrastructureFailure()
    {
        // Arrange
        string logs = "FOUNDRY_BOOTSTRAP_FAILED stage=package-restore detail=App.sln: error NU1301: Unable to load the service index";

        // Act
        ProbeOutcome result = _sut.Classify(logs);

        // Assert
        result.ShouldBeOfType<ProbeOutcome.InfrastructureFailure>();
    }

    [Fact]
    public void WhenLogsProduceWorkerBootstrapFailed_ReturnsInfrastructureFailure()
    {
        // Arrange — bootstrap sentinel triggers WorkerBootstrapFailed
        string logs = "FOUNDRY_BOOTSTRAP_FAILED stage=clone failed to clone repo";

        // Act
        ProbeOutcome result = _sut.Classify(logs);

        // Assert
        result.ShouldBeOfType<ProbeOutcome.InfrastructureFailure>();
    }

    [Fact]
    public void WhenLogsShowAgentStartedWithoutResultLine_ReturnsInfrastructureFailure()
    {
        // Arrange
        string logs = """{"type":"system","subtype":"init","model":"claude-opus-5-5"}""";

        // Act
        ProbeOutcome result = _sut.Classify(logs);

        // Assert
        result.ShouldBeOfType<ProbeOutcome.InfrastructureFailure>();
    }
}
