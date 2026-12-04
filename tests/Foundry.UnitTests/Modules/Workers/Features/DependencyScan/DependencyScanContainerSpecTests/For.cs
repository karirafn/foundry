using System.Text;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.DependencyScan;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.DependencyScan.DependencyScanContainerSpecTests;

public sealed class For
{
    private const string ReviewCommit = "abcdefabcdefabcdefabcdefabcdefabcdefabcd";
    private const string DefaultBranchHead = "1111111111111111111111111111111111111111";
    private const string HostEntry = "host.docker.internal:host-gateway";
    private static readonly Uri ProxyBaseUrl = new("http://host.docker.internal:5287/package-sources/");

    private static DependencyScanRequest Request(WorkerRunId runId, WorkerNuGetConfig? nuGetConfig = null) =>
        new(
            runId,
            "foundry-worker:latest",
            CommitSha.From(ReviewCommit),
            CommitSha.From(DefaultBranchHead),
            new WorkerResourceLimitsSnapshot(4096, 2.0, 512),
            HostEntry,
            nuGetConfig,
            RunSourceToken.Mint());

    [Fact]
    public void RunsTheScanScriptFromTheConfiguredWorkerImage()
    {
        // Act
        WorkerContainerSpec spec = DependencyScanContainerSpec.For(Request(WorkerRunId.New()));

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.Image.ShouldBe("foundry-worker:latest"),
            () => spec.Command.ShouldBe(["/opt/foundry/scan.sh"]),
            () => spec.MemoryLimitMb.ShouldBe(4096),
            () => spec.CpuLimit.ShouldBe(2.0),
            () => spec.PidsLimit.ShouldBe(512));
    }

    [Fact]
    public void PassesTheScanDeadlineAsTheSharedTimeoutMinusTheMargin()
    {
        // Act
        WorkerContainerSpec spec = DependencyScanContainerSpec.For(Request(WorkerRunId.New()));

        // Assert
        spec.EnvironmentVariables[DependencyScanContainerSpec.ScanDeadlineVariable]
            .ShouldBe(((int)(DependencyScanContainerSpec.ScanTimeout - TimeSpan.FromSeconds(60)).TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void IsHardenedLikeAWorker()
    {
        // Act
        WorkerContainerSpec spec = DependencyScanContainerSpec.For(Request(WorkerRunId.New()));

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.DroppedCapabilities.ShouldBe(WorkerHardeningSpec.DroppedCapabilities),
            () => spec.DroppedCapabilities.ShouldContain("ALL"),
            () => spec.Capabilities.ShouldBe(WorkerHardeningSpec.Capabilities),
            () => spec.SecurityOptions.ShouldBe(WorkerHardeningSpec.SecurityOptions),
            () => spec.ReadOnlyRootFilesystem.ShouldBeTrue(),
            () => spec.TmpfsMounts.ShouldBe(WorkerHardeningSpec.TmpfsMounts),
            () => spec.ScratchVolumePaths.ShouldBe(WorkerHardeningSpec.ScratchVolumePaths));
    }

    [Fact]
    public void MountsTheRunsHandOffVolumeReadOnly()
    {
        // Arrange
        WorkerRunId runId = WorkerRunId.New();

        // Act
        WorkerContainerSpec spec = DependencyScanContainerSpec.For(Request(runId));

        // Assert
        spec.VolumeMounts.ShouldBe(
            [new VolumeMount(WorkerVolumeNames.HandOffVolumeName(runId), WorkerVolumeNames.HandOffContainerPath, ReadOnly: true)]);
    }

    [Fact]
    public void PassesTheReviewedCommitAndTheDefaultBranchHead()
    {
        // Act
        WorkerContainerSpec spec = DependencyScanContainerSpec.For(Request(WorkerRunId.New()));

        // Assert
        spec.EnvironmentVariables.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables["REVIEW_COMMIT"].ShouldBe(ReviewCommit),
            () => spec.EnvironmentVariables["BASE_DEFAULT_SHA"].ShouldBe(DefaultBranchHead));
    }

    [Fact]
    public void WhenTheRepositoryHasAWorkerNuGetConfig_PassesItAndTheProxyAsTheReviewContainerDoes()
    {
        // Arrange
        const string xml = "<configuration><packageSources /></configuration>";

        // Act
        WorkerContainerSpec spec = DependencyScanContainerSpec.For(
            Request(WorkerRunId.New(), new WorkerNuGetConfig(xml, ProxyBaseUrl)));

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => Encoding.UTF8.GetString(Convert.FromBase64String(spec.EnvironmentVariables["FOUNDRY_NUGET_CONFIG"])).ShouldBe(xml),
            () => spec.EnvironmentVariables["FOUNDRY_PACKAGE_PROXY_URL"].ShouldBe(ProxyBaseUrl.AbsoluteUri),
            () => spec.ExtraHosts.ShouldBe([HostEntry]));
    }

    [Fact]
    public void WhenTheRepositoryHasNoWorkerNuGetConfig_SetsNeitherPackageSourceVariable()
    {
        // Act
        WorkerContainerSpec spec = DependencyScanContainerSpec.For(Request(WorkerRunId.New()));

        // Assert
        spec.EnvironmentVariables.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables.ShouldNotContainKey("FOUNDRY_NUGET_CONFIG"),
            () => spec.EnvironmentVariables.ShouldNotContainKey("FOUNDRY_PACKAGE_PROXY_URL"));
    }

    [Fact]
    public void CarriesNoProviderTokenAndNoClaudeVariable()
    {
        // Act
        WorkerContainerSpec spec = DependencyScanContainerSpec.For(
            Request(WorkerRunId.New(), new WorkerNuGetConfig("<configuration />", ProxyBaseUrl)));

        // Assert
        spec.EnvironmentVariables.Keys.ShouldBe(
            ["REVIEW_COMMIT", "BASE_DEFAULT_SHA", "FOUNDRY_SCAN_DEADLINE_SECONDS", "FOUNDRY_NUGET_CONFIG", "FOUNDRY_PACKAGE_PROXY_URL"],
            ignoreOrder: true);
    }

    [Fact]
    public void IsLabelledAsATransientScanOfTheRunAndNotAsAWorker()
    {
        // Arrange
        WorkerRunId runId = WorkerRunId.New();

        // Act
        WorkerContainerSpec spec = DependencyScanContainerSpec.For(Request(runId));

        // Assert
        spec.Labels.ShouldSatisfyAllConditions(
            () => spec.Labels["foundry.scan-run-id"].ShouldBe(runId.Value.ToString()),
            () => spec.Labels["foundry.transient"].ShouldBe("true"),
            () => spec.Labels.ShouldNotContainKey("foundry.worker-run-id"));
    }
}
