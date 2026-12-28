using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.Restore;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Docker;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publisher.PublisherContainerSpecTests;

public sealed class ForRestore
{
    private const int DirectoryMode = 0b111_101_101;
    private const int OwnerReadOnly = 0b100_000_000;
    private const string Head = "4f0c1b5a9e2d3c4b5a69788796a5b4c3d2e1f0a9";
    private const string FontBlob = "5555555555555555555555555555555555555555";
    private const string LogoBlob = "6666666666666666666666666666666666666666";
    private const string OldLogoBlob = "7777777777777777777777777777777777777777";
    private static readonly string FontSha256 = new('a', 64);
    private static readonly string LogoSha256 = new('b', 64);

    private static readonly RestoreRequest Request = new(
        new Uri("https://github.com/owner/repo.git"),
        "ghp_token",
        BranchName.From("feat/42-add-font"),
        CommitSha.From(Head),
        new CommitIdentity("Foundry", "1+foundry@users.noreply.github.com"),
        [
            new RevertedFileRestoreFile("fonts/Archivo latin.woff2", FontBlob, FontSha256, "100644", restoredBlobId: null),
            new RevertedFileRestoreFile("img/logo.png", LogoBlob, LogoSha256, "100755", OldLogoBlob),
        ],
        new WorkerResourceLimitsSnapshot(2048, 1.5, 512));

    [Fact]
    public void RunsThePublisherImageInRestoreModeWithTheBranchExpectedHeadAndAccount()
    {
        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForRestore(Request);

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.Image.ShouldBe(WorkerImageNames.PublisherImageName),
            () => spec.Command.ShouldBe(["restore"]),
            () => spec.EnvironmentVariables.ShouldBe(new Dictionary<string, string>
            {
                ["CLONE_URL"] = "https://github.com/owner/repo.git",
                ["GIT_PAT"] = "ghp_token",
                ["RUN_BRANCH"] = "feat/42-add-font",
                ["EXPECTED_HEAD"] = Head,
                ["AUTHOR_NAME"] = "Foundry",
                ["AUTHOR_EMAIL"] = "1+foundry@users.noreply.github.com",
            }));
    }

    [Fact]
    public void DeclaresOneRequestLinePerFileWithThePathLast_ReadableOnlyByThePublisher()
    {
        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForRestore(Request);

        // Assert
        spec.Files.ShouldBe(
        [
            new ContainerFile.Directory("/handoff/in", 10001, 10001, DirectoryMode),
            new ContainerFile.Directory("/handoff/in/restore", 10001, 10001, DirectoryMode),
            new ContainerFile.Regular(
                "/handoff/in/restore/files.tsv",
                $"{FontBlob}\t{FontSha256}\t100644\tnone\tfonts/Archivo latin.woff2\n"
                    + $"{LogoBlob}\t{LogoSha256}\t100755\t{OldLogoBlob}\timg/logo.png\n",
                10001,
                10001,
                OwnerReadOnly),
        ]);
    }

    [Fact]
    public void UploadsTheRequestToAnAnonymousVolumeAtTheHandOffPath_MountingNoNamedVolume()
    {
        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForRestore(Request);

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.ScratchVolumePaths.ShouldBe([.. WorkerHardeningSpec.PublisherScratchVolumePaths, "/handoff"]),
            () => spec.VolumeMounts.ShouldBeEmpty(),
            () => spec.Labels.ShouldNotContainKey(PublisherContainerSpec.RunIdLabelKey),
            () => spec.Labels[PublisherContainerSpec.TransientLabelKey].ShouldBe("true"));
    }

    [Fact]
    public void IsHardenedLikeEveryPublisherModeUnderThePublishLimits()
    {
        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForRestore(Request);

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.Capabilities.ShouldBeEmpty(),
            () => spec.DroppedCapabilities.ShouldContain("ALL"),
            () => spec.ReadOnlyRootFilesystem.ShouldBeTrue(),
            () => spec.MemoryLimitMb.ShouldBe(2048),
            () => spec.CpuLimit.ShouldBe(1.5),
            () => spec.PidsLimit.ShouldBe(512));
    }
}
