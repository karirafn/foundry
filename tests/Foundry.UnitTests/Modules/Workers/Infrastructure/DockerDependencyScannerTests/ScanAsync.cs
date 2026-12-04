using System.Net;

using Docker.DotNet;
using Docker.DotNet.Models;

using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.DependencyScan;
using Foundry.Modules.Workers.Infrastructure;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;

using Microsoft.Extensions.Logging;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Infrastructure.DockerDependencyScannerTests;

public sealed class ScanAsync
{
    private const string ContainerId = "scan-1";

    private readonly ManualTimeProvider _timeProvider = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private readonly CapturingLogger<DockerDependencyScanner> _logger = new();
    private readonly RunSourceToken _sourceToken = RunSourceToken.Mint();

    private DockerDependencyScanner BuildSut(FakeDockerContainerRuntime runtime) =>
        new(runtime, _timeProvider, _logger);

    private DependencyScanRequest Request() =>
        new(
            WorkerRunId.New(),
            "foundry-worker:latest",
            CommitSha.From("abcdefabcdefabcdefabcdefabcdefabcdefabcd"),
            CommitSha.From("1111111111111111111111111111111111111111"),
            new WorkerResourceLimitsSnapshot(MemoryLimitMb: 2048, CpuLimit: 1.5, PidsLimit: 512),
            "host.docker.internal:host-gateway",
            NuGetConfig: null,
            _sourceToken);

    private static ScanStatus DotnetStatus(DependencyScanFacts scan) =>
        scan.Tools.Single(status => status.Tool == DependencyScanTool.Dotnet).Status;

    [Fact]
    public async Task WhenTheScanExits_ParsesItsTimestampedLogs()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithGetAllLogsResult(
                "2026-11-30T12:00:01.000000001Z FOUNDRY_SCAN_STATUS dotnet base scanned\n"
                + "2026-11-30T12:00:02.000000001Z FOUNDRY_SCAN_STATUS dotnet head failed restore\n");

        // Act
        DependencyScanFacts scan = await BuildSut(runtime).ScanAsync(Request(), CancellationToken.None);

        // Assert
        DotnetStatus(scan).ShouldBe(ScanStatus.Failed(ScanFailureReason.Restore));
        runtime.LastGetAllLogsContainerId.ShouldBe(ContainerId);
    }

    [Fact]
    public async Task RunsTheScanScriptAndRemovesTheContainerAfterwards()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithGetAllLogsResult("FOUNDRY_SCAN_STATUS dotnet base scanned\nFOUNDRY_SCAN_STATUS dotnet head scanned\n");

        // Act
        await BuildSut(runtime).ScanAsync(Request(), CancellationToken.None);

        // Assert
        CreateContainerParameters create = runtime.LastCreateAndStartParameters.ShouldNotBeNull();
        create.Cmd.ShouldBe(["/opt/foundry/scan.sh"]);
        runtime.CallLog.ShouldBe([$"wait:{ContainerId}", $"remove:{ContainerId}"]);
    }

    [Fact]
    public async Task WhenTheScanRunsPastFifteenMinutes_EveryToolFailsWithTimeoutAndTheContainerIsRemoved()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithWaitBlockingUntilCancelled();
        Task<DependencyScanFacts> scanning = BuildSut(runtime).ScanAsync(Request(), CancellationToken.None);

        // Act
        _timeProvider.Advance(TimeSpan.FromMinutes(15));
        DependencyScanFacts scan = await scanning;

        // Assert
        DotnetStatus(scan).ShouldBe(ScanStatus.Failed(ScanFailureReason.Timeout));
        runtime.LastGetAllLogsContainerId.ShouldBe(ContainerId);
        runtime.LastRemoveContainerId.ShouldBe(ContainerId);
    }

    [Fact]
    public async Task BeforeFifteenMinutes_TheScanIsStillAwaited()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithWaitBlockingUntilCancelled();
        Task<DependencyScanFacts> scanning = BuildSut(runtime).ScanAsync(Request(), CancellationToken.None);

        // Act
        _timeProvider.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));

        // Assert
        scanning.IsCompleted.ShouldBeFalse();
        _timeProvider.Advance(TimeSpan.FromSeconds(1));
        DotnetStatus(await scanning).ShouldBe(ScanStatus.Failed(ScanFailureReason.Timeout));
    }

    [Fact]
    public async Task WhenDockerRejectsTheScan_EveryToolFailsWithToolErrorWithoutThrowing()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithCreateAndStartThrowing(new DockerApiException(HttpStatusCode.NotFound, "No such image: foundry-worker:latest"));

        // Act
        DependencyScanFacts scan = await BuildSut(runtime).ScanAsync(Request(), CancellationToken.None);

        // Assert
        DotnetStatus(scan).ShouldBe(ScanStatus.Failed(ScanFailureReason.ToolError));
        runtime.LastRemoveContainerId.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTheDispatchIsCancelled_TheCancellationPropagatesAndTheContainerIsRemoved()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithWaitBlockingUntilCancelled();
        using CancellationTokenSource dispatch = new();
        Task<DependencyScanFacts> scanning = BuildSut(runtime).ScanAsync(Request(), dispatch.Token);

        // Act
        await dispatch.CancelAsync();

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(scanning);
        runtime.LastRemoveContainerId.ShouldBe(ContainerId);
    }

    private string OutputTail() =>
        _logger.Entries
            .Where(entry => entry.Level == LogLevel.Warning && entry.Message.Contains("did not fully succeed", StringComparison.Ordinal))
            .ShouldHaveSingleItem()
            .Message;

    private static string Lines(int count) =>
        string.Concat(Enumerable.Range(1, count).Select(line => $"line {line}\n"));

    [Fact]
    public async Task WhenTheScanTimesOut_ItLogsTheOutputTailWithTheRunId()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithWaitBlockingUntilCancelled()
            .WithGetAllLogsResult("Restoring packages for /src/app.csproj...\n");
        DependencyScanRequest request = Request();
        Task<DependencyScanFacts> scanning = BuildSut(runtime).ScanAsync(request, CancellationToken.None);

        // Act
        _timeProvider.Advance(TimeSpan.FromMinutes(15));
        await scanning;

        // Assert
        OutputTail().ShouldSatisfyAllConditions(
            tail => tail.ShouldContain(request.RunId.ToString()),
            tail => tail.ShouldContain("Restoring packages for /src/app.csproj..."));
    }

    [Fact]
    public async Task WhenAToolFails_ItLogsTheOutputTailWithTheRunId()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithGetAllLogsResult(
                "error NU1301: Unable to load the service index\n"
                + "FOUNDRY_SCAN_STATUS dotnet base failed restore\n"
                + "FOUNDRY_SCAN_STATUS dotnet head scanned\n");
        DependencyScanRequest request = Request();

        // Act
        await BuildSut(runtime).ScanAsync(request, CancellationToken.None);

        // Assert
        OutputTail().ShouldSatisfyAllConditions(
            tail => tail.ShouldContain(request.RunId.ToString()),
            tail => tail.ShouldContain("error NU1301: Unable to load the service index"));
    }

    [Fact]
    public async Task WhenTheOutputIsMalformed_ItLogsTheOutputTail()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithGetAllLogsResult("bash: /opt/foundry/scan.sh: No such file or directory\n");

        // Act
        await BuildSut(runtime).ScanAsync(Request(), CancellationToken.None);

        // Assert
        OutputTail().ShouldContain("bash: /opt/foundry/scan.sh: No such file or directory");
    }

    [Fact]
    public async Task WhenEveryToolSucceeds_NoOutputTailIsLogged()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithGetAllLogsResult(
                "FOUNDRY_SCAN_STATUS dotnet base scanned\n"
                + "FOUNDRY_SCAN_STATUS dotnet head scanned\n"
                + "FOUNDRY_SCAN_STATUS npm base not_applicable\n"
                + "FOUNDRY_SCAN_STATUS npm head not_applicable\n");

        // Act
        await BuildSut(runtime).ScanAsync(Request(), CancellationToken.None);

        // Assert
        _logger.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheOutputTailRedactsEveryOccurrenceOfTheRunSourceToken()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithGetAllLogsResult(
                $"<add key=\"ClearTextPassword\" value=\"{_sourceToken.Value}\" />\n"
                + $"retrying with {_sourceToken.Value}{_sourceToken.Value}\n"
                + "FOUNDRY_SCAN_STATUS dotnet base failed restore\n");

        // Act
        await BuildSut(runtime).ScanAsync(Request(), CancellationToken.None);

        // Assert
        OutputTail().ShouldSatisfyAllConditions(
            tail => tail.ShouldNotContain(_sourceToken.Value),
            tail => tail.ShouldContain("<add key=\"ClearTextPassword\" value=\"[redacted]\" />"),
            tail => tail.ShouldContain("retrying with [redacted][redacted]"));
    }

    [Fact]
    public async Task TheOutputTailKeepsOnlyTheLastTwoHundredLines()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithWaitBlockingUntilCancelled()
            .WithGetAllLogsResult(Lines(500));
        Task<DependencyScanFacts> scanning = BuildSut(runtime).ScanAsync(Request(), CancellationToken.None);

        // Act
        _timeProvider.Advance(TimeSpan.FromMinutes(15));
        await scanning;

        // Assert
        string[] outputLines = OutputTail().Split('\n').Where(line => line.StartsWith("line ", StringComparison.Ordinal)).ToArray();
        outputLines.ShouldSatisfyAllConditions(
            () => outputLines.Length.ShouldBe(200),
            () => outputLines[0].ShouldBe("line 301"),
            () => outputLines[^1].ShouldBe("line 500"));
    }

    [Fact]
    public async Task WhenTheTimedOutScansOutputCannotBeRead_ItLogsWhyAndStillFailsWithTimeoutAndRemovesTheContainer()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithWaitBlockingUntilCancelled()
            .WithGetAllLogs(_ => throw new DockerApiException(HttpStatusCode.NotFound, "No such container: scan-1"));
        Task<DependencyScanFacts> scanning = BuildSut(runtime).ScanAsync(Request(), CancellationToken.None);

        // Act
        _timeProvider.Advance(TimeSpan.FromMinutes(15));
        DependencyScanFacts scan = await scanning;

        // Assert
        scan.ShouldSatisfyAllConditions(
            () => DotnetStatus(scan).ShouldBe(ScanStatus.Failed(ScanFailureReason.Timeout)),
            () => runtime.LastRemoveContainerId.ShouldBe(ContainerId),
            () => _logger.Entries.ShouldContain(entry =>
                entry.Level == LogLevel.Warning
                && entry.Message.Contains("Could not read the output of dependency scan of run", StringComparison.Ordinal)
                && entry.Message.Contains("No such container", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task WhenTheDispatchIsCancelledWhileTheTimedOutScansOutputIsRead_TheCancellationPropagatesAndTheContainerIsRemoved()
    {
        // Arrange
        using CancellationTokenSource dispatch = new();
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithWaitBlockingUntilCancelled()
            .WithGetAllLogs(token =>
            {
                dispatch.Cancel();
                token.ThrowIfCancellationRequested();
                return "never read";
            });
        Task<DependencyScanFacts> scanning = BuildSut(runtime).ScanAsync(Request(), dispatch.Token);

        // Act
        _timeProvider.Advance(TimeSpan.FromMinutes(15));

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(scanning);
        runtime.LastRemoveContainerId.ShouldBe(ContainerId);
    }
}
