using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Checks;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Checks.ChecksContainerSpecTests;

public sealed class For
{
    private static readonly ChecksRunId RunId = ChecksRunId.New();

    private static ChecksContainerRequest Request(bool nestedDocker = false, WorkerNuGetConfig? nuGetConfig = null) =>
        new(
            RunId,
            "foundry-worker:latest",
            CommitSha.From("abcdefabcdefabcdefabcdefabcdefabcdefabcd"),
            new WorkerResourceLimitsSnapshot(MemoryLimitMb: 2048, CpuLimit: 1.5, PidsLimit: 512),
            "host.docker.internal:host-gateway",
            nuGetConfig,
            RunSourceToken.Mint(),
            nestedDocker);

    [Fact]
    public void RunsTheWrapperFromTheWorkerImageUnderTheWorkerHardening()
    {
        // Act
        WorkerContainerSpec spec = ChecksContainerSpec.For(Request());

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.Image.ShouldBe("foundry-worker:latest"),
            () => spec.Command.ShouldBe(["/opt/foundry/checks.sh"]),
            () => spec.Capabilities.ShouldBe(WorkerHardeningSpec.Capabilities),
            () => spec.DroppedCapabilities.ShouldBe(WorkerHardeningSpec.DroppedCapabilities),
            () => spec.SecurityOptions.ShouldBe(WorkerHardeningSpec.SecurityOptions),
            () => spec.ReadOnlyRootFilesystem.ShouldBeTrue(),
            () => spec.UnmaskSystemPaths.ShouldBeFalse(),
            () => spec.Devices.ShouldBeEmpty(),
            () => spec.MemoryLimitMb.ShouldBe(2048),
            () => spec.ExtraHosts.ShouldBe(["host.docker.internal:host-gateway"]));
    }

    [Fact]
    public void PassesTheCommitAndAHostOwnedDeadlineAndNoCredential()
    {
        // Act
        WorkerContainerSpec spec = ChecksContainerSpec.For(Request());

        // Assert
        spec.EnvironmentVariables.ShouldBe(
            new Dictionary<string, string>
            {
                ["REVIEW_COMMIT"] = "abcdefabcdefabcdefabcdefabcdefabcdefabcd",
                ["FOUNDRY_CHECKS_DEADLINE_SECONDS"] = "1740",
            },
            ignoreOrder: true);
    }

    [Fact]
    public void PassesTheProxyNuGetConfigWhenTheRepositoryDeclaresPackageSources()
    {
        // Act
        WorkerContainerSpec spec = ChecksContainerSpec.For(
            Request(nuGetConfig: new WorkerNuGetConfig("<configuration />", new Uri("http://host.docker.internal:5287/package-sources/"))));

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables["FOUNDRY_NUGET_CONFIG"].ShouldBe(Convert.ToBase64String("<configuration />"u8.ToArray())),
            () => spec.EnvironmentVariables["FOUNDRY_PACKAGE_PROXY_URL"].ShouldBe("http://host.docker.internal:5287/package-sources/"));
    }

    [Fact]
    public void MountsTheRunsOwnHandOffVolumeReadOnlyAndLabelsTheContainerWithTheRun()
    {
        // Act
        WorkerContainerSpec spec = ChecksContainerSpec.For(Request());

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.VolumeMounts.ShouldBe([new VolumeMount(WorkerVolumeNames.HandOffVolumeName(RunId), "/handoff", ReadOnly: true)]),
            () => spec.Labels["foundry.checks-run-id"].ShouldBe(RunId.Value.ToString()),
            () => spec.Labels["foundry.transient"].ShouldBe("true"),
            () => spec.Labels.ShouldNotContainKey("foundry.worker-run-id"));
    }

    [Fact]
    public void WithNestedDockerOn_GetsTheRootlessDindAllowancesAndADaemon()
    {
        // Act
        WorkerContainerSpec spec = ChecksContainerSpec.For(Request(nestedDocker: true));

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables["FOUNDRY_NESTED_DOCKER"].ShouldBe("1"),
            () => spec.Capabilities.ShouldBe(RootlessDindRunSpec.Capabilities),
            () => spec.SecurityOptions.ShouldBe(RootlessDindRunSpec.SecurityOptions),
            () => spec.Devices.ShouldBe(RootlessDindRunSpec.Devices),
            () => spec.UnmaskSystemPaths.ShouldBeTrue(),
            () => spec.ScratchVolumePaths.ShouldContain(RootlessDindRunSpec.DataRootContainerPath),
            () => spec.ReadOnlyRootFilesystem.ShouldBeTrue());
    }

    [Fact]
    public void WithNestedDockerOff_GetsNoDaemon()
    {
        // Act
        WorkerContainerSpec spec = ChecksContainerSpec.For(Request(nestedDocker: false));

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables.ShouldNotContainKey("FOUNDRY_NESTED_DOCKER"),
            () => spec.ScratchVolumePaths.ShouldNotContain(RootlessDindRunSpec.DataRootContainerPath));
    }
}
