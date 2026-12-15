using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.Rebase;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publisher.PublisherContainerSpecTests;

public sealed class ForRebase
{
    private static readonly RebaseRequest Request = new(
        new Uri("https://github.com/owner/repo.git"),
        "ghp_token",
        BranchName.From("feat/42-add-retry"),
        new CommitIdentity("Foundry", "1+foundry@users.noreply.github.com"),
        new WorkerResourceLimitsSnapshot(2048, 1.5, 512),
        CheckOnly: false);

    [Fact]
    public void RunsThePublisherImageInRebaseModeWithTheBranchAndCommitter()
    {
        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForRebase(Request);

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.Image.ShouldBe(WorkerImageNames.PublisherImageName),
            () => spec.Command.ShouldBe(["rebase"]),
            () => spec.EnvironmentVariables.ShouldBe(new Dictionary<string, string>
            {
                ["CLONE_URL"] = "https://github.com/owner/repo.git",
                ["GIT_PAT"] = "ghp_token",
                ["RUN_BRANCH"] = "feat/42-add-retry",
                ["AUTHOR_NAME"] = "Foundry",
                ["AUTHOR_EMAIL"] = "1+foundry@users.noreply.github.com",
            }));
    }

    [Fact]
    public void ACheckOnlyRequest_AsksThePublisherNotToPush()
    {
        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForRebase(Request with { CheckOnly = true });

        // Assert
        spec.EnvironmentVariables["REBASE_CHECK_ONLY"].ShouldBe("1");
    }

    [Fact]
    public void UsesTheRequestsPublishLimits()
    {
        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForRebase(Request);

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.MemoryLimitMb.ShouldBe(2048),
            () => spec.CpuLimit.ShouldBe(1.5),
            () => spec.PidsLimit.ShouldBe(512));
    }

    [Fact]
    public void IsHardenedLikeEveryPublisherMode()
    {
        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForRebase(Request);

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.Capabilities.ShouldBeEmpty(),
            () => spec.DroppedCapabilities.ShouldContain("ALL"),
            () => spec.ReadOnlyRootFilesystem.ShouldBeTrue(),
            () => spec.ScratchVolumePaths.ShouldBe(WorkerHardeningSpec.PublisherScratchVolumePaths));
    }

    [Fact]
    public void MountsNoHandOffVolumeAndCarriesOnlyTheTransientLabel()
    {
        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForRebase(Request);

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.VolumeMounts.ShouldBeEmpty(),
            () => spec.Labels.ShouldNotContainKey(PublisherContainerSpec.RunIdLabelKey),
            () => spec.Labels[PublisherContainerSpec.TransientLabelKey].ShouldBe("true"));
    }
}
