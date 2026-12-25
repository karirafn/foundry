using System.Net;

using Docker.DotNet;
using Docker.DotNet.Models;

using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Checks;
using Foundry.Modules.Workers.Infrastructure;
using Foundry.Shared;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.UnitTests.Modules.Workers.Infrastructure.DockerDependencyScannerTests;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Infrastructure.DockerChecksContainerTests;

public sealed class RunAsync
{
    private const string ContainerId = "checks-1";

    private readonly ManualTimeProvider _timeProvider = new(new DateTimeOffset(2026, 12, 22, 1, 0, 0, TimeSpan.Zero));
    private readonly RunSourceToken _sourceToken = RunSourceToken.Mint();

    private DockerChecksContainer BuildSut(FakeDockerContainerRuntime runtime) =>
        new(runtime, _timeProvider, NullLogger<DockerChecksContainer>.Instance);

    private ChecksContainerRequest Request() =>
        new(
            ChecksRunId.New(),
            "foundry-worker:latest",
            CommitSha.From("abcdefabcdefabcdefabcdefabcdefabcdefabcd"),
            new WorkerResourceLimitsSnapshot(MemoryLimitMb: 2048, CpuLimit: 1.5, PidsLimit: 512),
            "host.docker.internal:host-gateway",
            NuGetConfig: null,
            _sourceToken,
            NestedDocker: false);

    [Fact]
    public async Task WhenTheContainerExits_ItsResultLineIsTheResultAndItsOutputTheRedactedTail()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithInspectResponse(new ContainerInspectResponse { State = new ContainerState { OOMKilled = false } })
            .WithGetAllLogsResult(
                $"2026-12-22T01:00:01.000000001Z restore with {_sourceToken.Value}\n"
                + "2026-12-22T01:00:02.000000001Z FOUNDRY_CHECKS_RESULT exit 1\n");

        // Act
        ChecksAttempt attempt = await BuildSut(runtime).RunAsync(Request(), CancellationToken.None);

        // Assert
        attempt.ShouldSatisfyAllConditions(
            () => attempt.Result.ShouldBe(new ChecksRunResult.Failed(1)),
            () => attempt.LogTail.ShouldBe("restore with [redacted]"),
            () => runtime.LastRemoveContainerId.ShouldBe(ContainerId));
    }

    [Fact]
    public async Task WhenTheContainerWasKilledForMemory_TheRunCouldNotRun()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithInspectResponse(new ContainerInspectResponse { State = new ContainerState { OOMKilled = true } })
            .WithGetAllLogsResult("building\n");

        // Act
        ChecksAttempt attempt = await BuildSut(runtime).RunAsync(Request(), CancellationToken.None);

        // Assert
        attempt.Result.ShouldBe(new ChecksRunResult.CouldNotRun(ChecksRunFault.OutOfMemory));
    }

    [Fact]
    public async Task WhenDockerCannotStartTheContainer_TheRunCouldNotRun()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithCreateAndStartThrowing(new DockerApiException(HttpStatusCode.InternalServerError, "no such image"));

        // Act
        ChecksAttempt attempt = await BuildSut(runtime).RunAsync(Request(), CancellationToken.None);

        // Assert
        attempt.ShouldSatisfyAllConditions(
            () => attempt.Result.ShouldBe(new ChecksRunResult.CouldNotRun(ChecksRunFault.ContainerFailed)),
            () => attempt.LogTail.ShouldContain("no such image"));
    }

    [Fact]
    public async Task WhenTheRunPassesThirtyMinutes_ItFailsAndTheContainerIsRemoved()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId(ContainerId)
            .WithWaitBlockingUntilCancelled()
            .WithGetAllLogsResult("still testing\n");
        Task<ChecksAttempt> running = BuildSut(runtime).RunAsync(Request(), CancellationToken.None);

        // Act
        _timeProvider.Advance(TimeSpan.FromMinutes(30));
        ChecksAttempt attempt = await running;

        // Assert
        attempt.ShouldSatisfyAllConditions(
            () => attempt.Result.ShouldBe(new ChecksRunResult.Failed(ExitCode: null)),
            () => attempt.LogTail.ShouldBe("still testing"),
            () => runtime.LastRemoveContainerId.ShouldBe(ContainerId));
    }

    [Fact]
    public async Task RemovingLeftovers_RemovesEveryChecksContainerAndChecksRunVolume()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithListResponse([new ContainerListResponse { ID = "left-behind" }])
            .WithVolumeListResponse([("foundry-handoff-1", new Dictionary<string, string> { ["foundry.checks-run-id"] = "1" })]);

        // Act
        await BuildSut(runtime).RemoveLeftoversAsync(CancellationToken.None);

        // Assert
        runtime.ShouldSatisfyAllConditions(
            () => runtime.LastListParameters.ShouldNotBeNull().All.ShouldBe(true),
            () => runtime.LastListParameters!.Filters["label"].Keys.ShouldBe(["foundry.checks-run-id"]),
            () => runtime.LastRemoveContainerId.ShouldBe("left-behind"),
            () => runtime.LastListVolumesByLabelKey.ShouldBe("foundry.checks-run-id"),
            () => runtime.AllRemovedVolumeNames.ShouldBe(["foundry-handoff-1"]));
    }
}
