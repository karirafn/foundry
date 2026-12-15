using System.Text;
using System.Text.Json;

using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Modules.Workers.Infrastructure;
using Foundry.Shared.Infrastructure.Docker;
using Foundry.UnitTests.Fakes.Workers;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Infrastructure.DockerPublisherTests;

public sealed class PrepareAuditAsync
{
    private static DockerPublisher BuildSut(FakeDockerContainerRuntime runtime) =>
        new(runtime, NullLogger<DockerPublisher>.Instance);

    [Fact]
    public async Task WhenThePacketIsOverMaxArgStrlen_ReachesReadyWithEveryInputUploadedAsAFile()
    {
        // Arrange
        string packetJson = JsonSerializer.Serialize(new
        {
            runs = Enumerable.Range(0, 4_000).Select(i => new { id = i, summary = $"run {i} — Þórður's audit evidence" }),
        });
        Encoding.UTF8.GetByteCount(packetJson).ShouldBeGreaterThan(IDockerContainerRuntime.MaxArgStringBytes);
        AuditPrepareRequest request = new(
            WorkerRunId.New(),
            packetJson,
            "[]",
            "[{\"name\":\"owner/repo\"}]",
            "{\"accepted\":3}",
            FrictionJson: null,
            Source: null,
            Target: null,
            new WorkerResourceLimitsSnapshot(MemoryLimitMb: 2048, CpuLimit: 1.5, PidsLimit: 512));
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId("publisher-1")
            .WithWaitExitCode(0)
            .WithGetAllLogsResult("2026-12-10T10:00:00.000000000Z FOUNDRY_AUDIT_READY\n");

        // Act
        AuditPrepareOutcome outcome = await BuildSut(runtime).PrepareAuditAsync(request, CancellationToken.None);

        // Assert
        IReadOnlyList<ContainerFile> files = runtime.LastCreateAndStartFiles.ShouldNotBeNull();
        outcome.ShouldSatisfyAllConditions(
            () => outcome.ShouldBe(new AuditPrepareOutcome.Prepared(Source: null, CommitNotOnRemote: false, Target: null)),
            () => (runtime.LastCreateAndStartParameters.ShouldNotBeNull().Env ?? [])
                .ShouldNotContain(entry => entry.StartsWith("AUDIT_", StringComparison.Ordinal)),
            () => files.Select(f => f.Path).ShouldBe(
            [
                "/handoff/in",
                "/handoff/in/audit",
                "/handoff/in/audit/packet.json",
                "/handoff/in/audit/suggestions.json",
                "/handoff/in/audit/repositories.json",
                "/handoff/in/audit/track-record.json",
            ]),
            () => files.OfType<ContainerFile.Regular>()
                .Single(f => f.Path == "/handoff/in/audit/packet.json")
                .Content.ShouldBe(packetJson));
    }

    [Fact]
    public async Task WhenATargetIsRequested_ReadsTheTargetLinesTheContainerPrinted()
    {
        // Arrange
        AuditPrepareRequest request = new(
            WorkerRunId.New(),
            "{}",
            "[]",
            "[]",
            TrackRecordJson: null,
            FrictionJson: null,
            Source: null,
            new AuditTargetRequest(new Uri("https://github.com/owner/app.git"), "target-token"),
            new WorkerResourceLimitsSnapshot(MemoryLimitMb: 2048, CpuLimit: 1.5, PidsLimit: 512));
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId("publisher-1")
            .WithWaitExitCode(0)
            .WithGetAllLogsResult(
                "2026-12-15T10:00:00.000000000Z FOUNDRY_TARGET_PATH src/App.cs\n"
                + "2026-12-15T10:00:00.000000000Z FOUNDRY_TARGET_READY\n"
                + "2026-12-15T10:00:00.000000000Z FOUNDRY_AUDIT_READY\n");

        // Act
        AuditPrepareOutcome outcome = await BuildSut(runtime).PrepareAuditAsync(request, CancellationToken.None);

        // Assert
        outcome.ShouldBeOfType<AuditPrepareOutcome.Prepared>().Target
            .ShouldBeOfType<AuditTarget.Bundled>().Paths.ShouldBe(["src/App.cs"]);
    }
}
