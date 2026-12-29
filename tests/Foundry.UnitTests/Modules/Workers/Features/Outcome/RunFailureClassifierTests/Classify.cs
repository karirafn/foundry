using Foundry.Modules.Credentials.Features.Usage;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.Shared;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.RunFailureClassifierTests;

public sealed class Classify
{
    private const string AgentStartedOutput =
        """2026-11-01T10:00:01.000000001Z {"type":"system","subtype":"init","model":"claude-opus-5-5"}""" + "\n";

    private static readonly IContainerOutputParser Parser =
        new ContainerOutputParser(NullLogger<ContainerOutputParser>.Instance, new PlanUsageWindowReader(), TimeProvider.System);

    // The line workers/entrypoint.sh prints (report_claude_signaled) when claude dies of a signal.
    private static string Marker(int signal, string oomKill) =>
        $"2026-11-01T10:05:00.000000001Z FOUNDRY_CLAUDE_SIGNALED signal={signal} status={128 + signal} pids_current=3 "
        + $"pids_peak=40 pids_max=4096 pids_refused=0 mem_current=1 mem_peak=2 mem_max=max oom_kill={oomKill}\n";

    // The line workers/entrypoint.sh prints from its EXIT trap (on_exit) whenever it ends by itself.
    private const string EndLine = "2026-11-01T10:06:00.000000001Z FOUNDRY_ENTRYPOINT_END status=255\n";

    private const string ErrorResultLine =
        """2026-11-01T10:05:59.000000001Z {"type":"result","subtype":"success","is_error":true,"result":"Something broke"}""" + "\n";

    private static ActiveRun Run() =>
        StartingRun.Begin(IssueId.New(), WorkerRunId.New())
            .Activate(ContainerId.From("container-1"), BranchName.From("feat/1-x"), MonitoredRepositoryId.New());

    private static WorkerStatus Exited(int exitCode, bool oomKilled = false) =>
        new(IsRunning: false, ExitCode: exitCode, FinishedAt: DateTimeOffset.UtcNow, OomKilled: oomKilled);

    private static FailureReason ClassifyExit(WorkerStatus status, string output) =>
        RunFailureClassifier.Classify(Parser, status, output, summary: null, Run());

    [Theory]
    [InlineData(137, 9)]
    [InlineData(143, 15)]
    public void WhenKilledWithAMarkerThatCountsNoOomKill_IsAgentKilledBySignal(int exitCode, int signal)
    {
        // Act
        FailureReason reason = ClassifyExit(Exited(exitCode), AgentStartedOutput + Marker(signal, "0"));

        // Assert
        reason.ShouldBe(new FailureReason.AgentKilled(signal));
        reason.CategoryToken.ShouldBe("agent_killed");
        reason.Summary.ShouldBe($"Worker's agent was killed by signal {signal} from inside the container");
    }

    [Fact]
    public void WhenKilledBeforeTheAgentStartedWithAMarker_IsAgentKilled()
    {
        // Act
        FailureReason reason = ClassifyExit(Exited(143), "cloning repository...\n" + Marker(15, "0"));

        // Assert
        reason.ShouldBe(new FailureReason.AgentKilled(15));
    }

    [Fact]
    public void WhenKilledWithAMarkerThatCountsAnOomKill_IsOutOfMemory()
    {
        // Act
        FailureReason reason = ClassifyExit(Exited(137), AgentStartedOutput + Marker(9, "1"));

        // Assert
        reason.ShouldBe(new FailureReason.ContainerError("Worker ran out of memory"));
    }

    [Theory]
    [InlineData(137)]
    [InlineData(143)]
    public void WhenKilledWithNoMarker_IsTerminatedOutsideFoundry(int exitCode)
    {
        // Act
        FailureReason reason = ClassifyExit(Exited(exitCode), AgentStartedOutput);

        // Assert
        reason.ShouldBe(new FailureReason.ContainerError("Worker container was terminated outside Foundry"));
    }

    [Fact]
    public void WhenKilledWithOnlyAMalformedMarker_IsTerminatedOutsideFoundry()
    {
        // Act
        FailureReason reason = ClassifyExit(Exited(143), AgentStartedOutput + Marker(15, "?"));

        // Assert
        reason.ShouldBe(new FailureReason.ContainerError("Worker container was terminated outside Foundry"));
    }

    [Fact]
    public void WhenSeveralMarkers_TheLastDecides()
    {
        // Arrange — the initial run was killed by the agent, the claude -c resume by the OOM killer
        string output = AgentStartedOutput + Marker(15, "0") + Marker(9, "1");

        // Act
        FailureReason reason = ClassifyExit(Exited(137), output);

        // Assert
        reason.ShouldBe(new FailureReason.ContainerError("Worker ran out of memory"));
    }

    [Fact]
    public void WhenSeveralMarkersAndTheLastCountsNoOomKill_IsAgentKilled()
    {
        // Arrange
        string output = AgentStartedOutput + Marker(9, "1") + Marker(15, "0");

        // Act
        FailureReason reason = ClassifyExit(Exited(143), output);

        // Assert
        reason.ShouldBe(new FailureReason.AgentKilled(15));
    }

    [Fact]
    public void WhenTheContainerIsOomKilled_IsOutOfMemoryWhateverTheMarker()
    {
        // Act
        FailureReason reason = ClassifyExit(Exited(137, oomKilled: true), AgentStartedOutput + Marker(9, "0"));

        // Assert
        reason.ShouldBe(new FailureReason.ContainerError("Worker ran out of memory"));
    }

    [Fact]
    public void WhenAnotherExitCodeCarriesAMarker_TheMarkerIsIgnored()
    {
        // Act
        FailureReason reason = ClassifyExit(Exited(1), AgentStartedOutput + Marker(15, "0"));

        // Assert
        reason.ShouldBe(new FailureReason.NonZeroExit(1));
    }

    [Fact]
    public void WhenExit255WithNoEndLineAfterTheAgentStarted_IsHostInterrupted()
    {
        // Act
        FailureReason reason = ClassifyExit(Exited(255), AgentStartedOutput);

        // Assert
        reason.ShouldBe(new FailureReason.HostInterrupted());
    }

    [Fact]
    public void WhenExit255WithNoEndLineBeforeTheAgentStarted_IsHostInterrupted()
    {
        // Act
        FailureReason reason = ClassifyExit(Exited(255), "cloning repository...\n");

        // Assert
        reason.ShouldBe(new FailureReason.HostInterrupted());
    }

    [Fact]
    public void WhenExit255WithNoEndLineAfterAResultLine_IsHostInterrupted()
    {
        // Act
        FailureReason reason = ClassifyExit(Exited(255), AgentStartedOutput + ErrorResultLine);

        // Assert
        reason.ShouldBe(new FailureReason.HostInterrupted());
    }

    [Fact]
    public void WhenExit255WithNoOutput_IsHostInterrupted()
    {
        // Act
        FailureReason reason = ClassifyExit(Exited(255), string.Empty);

        // Assert
        reason.ShouldBe(new FailureReason.HostInterrupted());
    }

    [Fact]
    public void WhenExit255WithAnEndLineAfterTheAgentStarted_IsNonZeroExit()
    {
        // Act
        FailureReason reason = ClassifyExit(Exited(255), AgentStartedOutput + EndLine);

        // Assert
        reason.ShouldBe(new FailureReason.NonZeroExit(255));
    }

    [Fact]
    public void WhenExit255WithAnEndLineBeforeTheAgentStarted_IsABootstrapFailure()
    {
        // Act
        FailureReason reason = ClassifyExit(Exited(255), "cloning repository...\n" + EndLine);

        // Assert
        reason.ShouldBeOfType<FailureReason.WorkerBootstrapFailed>();
    }

    [Fact]
    public void WhenExit255WithAnEndLineAfterAResultLine_IsNonZeroExitWithTheResultText()
    {
        // Arrange
        string output = AgentStartedOutput + ErrorResultLine + EndLine;

        // Act
        FailureReason reason = RunFailureClassifier.Classify(
            Parser, Exited(255), output, Parser.ParseRunResultSummary(output), Run());

        // Assert
        reason.ShouldBe(new FailureReason.NonZeroExit(255, "Something broke"));
    }

    [Fact]
    public void WhenExit255AndOomKilledWithNoEndLine_IsOutOfMemory()
    {
        // Act
        FailureReason reason = ClassifyExit(Exited(255, oomKilled: true), AgentStartedOutput);

        // Assert
        reason.ShouldBe(new FailureReason.ContainerError("Worker ran out of memory"));
    }

    [Fact]
    public void WhenExit255WithNoEndLineButASpecificCategory_TheCategoryWins()
    {
        // Act
        FailureReason reason = ClassifyExit(
            Exited(255),
            "2026-11-01T10:00:01.000000001Z FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=could not clone\n");

        // Assert
        reason.ShouldBeOfType<FailureReason.WorkerBootstrapFailed>().Detail.ShouldContain("stage=clone");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(254)]
    public void WhenAnotherExitCodeHasNoEndLine_IsNonZeroExit(int exitCode)
    {
        // Act
        FailureReason reason = ClassifyExit(Exited(exitCode), AgentStartedOutput);

        // Assert
        reason.ShouldBe(new FailureReason.NonZeroExit(exitCode));
    }

    [Fact]
    public void WhenTheContainerIsGoneWithNoEndLine_IsRemovedOutsideFoundry()
    {
        // Act
        FailureReason reason = RunFailureClassifier.Classify(Parser, status: null, AgentStartedOutput, summary: null, Run());

        // Assert
        reason.ShouldBe(new FailureReason.ContainerError("Worker container was removed outside Foundry"));
    }
}
