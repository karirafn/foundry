using System.Net;

using Docker.DotNet;
using Docker.DotNet.Models;

using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.DependencyScan;
using Foundry.Modules.Workers.Infrastructure;
using Foundry.Shared;
using Foundry.UnitTests.Fakes.Workers;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Infrastructure.DockerDependencyScannerTests;

public sealed class ScanAsync
{
    private const string ContainerId = "scan-1";

    private readonly ManualTimeProvider _timeProvider = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

    private DockerDependencyScanner BuildSut(FakeDockerContainerRuntime runtime) =>
        new(runtime, _timeProvider, NullLogger<DockerDependencyScanner>.Instance);

    private static DependencyScanRequest Request() =>
        new(
            WorkerRunId.New(),
            "foundry-worker:latest",
            CommitSha.From("abcdefabcdefabcdefabcdefabcdefabcdefabcd"),
            CommitSha.From("1111111111111111111111111111111111111111"),
            new WorkerResourceLimitsSnapshot(MemoryLimitMb: 2048, CpuLimit: 1.5, PidsLimit: 512),
            "host.docker.internal:host-gateway",
            NuGetConfig: null);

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
        runtime.LastGetAllLogsContainerId.ShouldBeNull();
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
}
