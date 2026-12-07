using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.Publish;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publisher.PublisherContainerSpecTests;

public sealed class ForPublish
{
    private static readonly IssueId IssueId = new(Guid.NewGuid());
    private static readonly CommitSha Commit = CommitSha.From("3333333333333333333333333333333333333333");

    [Fact]
    public void AConfirmedRun_SetsOneGitleaksFingerprintPerConfirmedFinding()
    {
        // Arrange
        PublishRequest request = Request(
        [
            new SecretFinding("src/store.ts", 3, Commit, "generic-api-key"),
            new SecretFinding("tests/my fixtures/a:b.ts", 41, Commit, "heroku-api-key"),
        ]);

        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForPublish(request);

        // Assert
        spec.EnvironmentVariables["CONFIRMED_FINDINGS"].ShouldBe(
            $"{Commit.Value}:src/store.ts:generic-api-key:3\n{Commit.Value}:tests/my fixtures/a:b.ts:heroku-api-key:41");
    }

    [Fact]
    public void ARunWithNoConfirmedFindings_LeavesTheVariableUnset()
    {
        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForPublish(Request([]));

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables.ShouldNotContainKey("CONFIRMED_FINDINGS"),
            () => spec.Command.ShouldBe(["publish"]));
    }

    [Fact]
    public void ARunListingScreenshots_SetsTheProviderTheRepositoryApiUrlAndTheNamesInOrder()
    {
        // Arrange
        PublishRequest request = Request([]) with
        {
            Screenshots = ScreenshotUploads.For(
                new WorkerProvider.GitHub(),
                "https://api.github.com/repos/owner/repo/issues",
                [Listed("before.png", "Before"), Listed("after.png", "After")]),
        };

        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForPublish(request);

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables["PROVIDER"].ShouldBe("github"),
            () => spec.EnvironmentVariables["REPOSITORY_API_URL"].ShouldBe("https://api.github.com/repos/owner/repo"),
            () => spec.EnvironmentVariables["SCREENSHOTS"].ShouldBe("before.png\nafter.png"));
    }

    [Fact]
    public void AGitLabRunListingScreenshots_SetsTheProjectApiUrlAndNoCaption()
    {
        // Arrange
        PublishRequest request = Request([]) with
        {
            Screenshots = ScreenshotUploads.For(
                new WorkerProvider.GitLab(),
                "https://gitlab.example.com/api/v4/projects/group%2Frepo/issues",
                [Listed("shot.png", "Secret caption")]),
        };

        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForPublish(request);

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables["PROVIDER"].ShouldBe("gitlab"),
            () => spec.EnvironmentVariables["REPOSITORY_API_URL"].ShouldBe("https://gitlab.example.com/api/v4/projects/group%2Frepo"),
            () => spec.EnvironmentVariables["SCREENSHOTS"].ShouldBe("shot.png"),
            () => spec.EnvironmentVariables.Values.ShouldNotContain(value => value.Contains("Secret caption")));
    }

    [Fact]
    public void ARunListingNoScreenshots_LeavesTheScreenshotVariablesUnset()
    {
        // Arrange
        PublishRequest request = Request([]) with
        {
            Screenshots = ScreenshotUploads.For(new WorkerProvider.GitHub(), "https://api.github.com/repos/owner/repo/issues", []),
        };

        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForPublish(request);

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables.ShouldNotContainKey("PROVIDER"),
            () => spec.EnvironmentVariables.ShouldNotContainKey("REPOSITORY_API_URL"),
            () => spec.EnvironmentVariables.ShouldNotContainKey("SCREENSHOTS"));
    }

    [Fact]
    public void ARunListingScreenshots_MountsTheIssuesScreenshotVolumeWritableAtScreenshots()
    {
        // Arrange
        PublishRequest request = Request([]) with
        {
            Screenshots = ScreenshotUploads.For(
                new WorkerProvider.GitHub(),
                "https://api.github.com/repos/owner/repo/issues",
                [Listed("after.png", "After")]),
        };

        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForPublish(request);

        // Assert
        spec.VolumeMounts.ShouldBe(
        [
            new VolumeMount(WorkerVolumeNames.HandOffVolumeName(request.RunId), "/handoff"),
            new VolumeMount($"foundry-screenshots-{IssueId.Value}", "/screenshots"),
        ]);
    }

    [Fact]
    public void ARunListingNoScreenshots_MountsOnlyTheHandOffVolume()
    {
        // Arrange
        PublishRequest request = Request([]);

        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForPublish(request);

        // Assert
        spec.VolumeMounts.ShouldBe([new VolumeMount(WorkerVolumeNames.HandOffVolumeName(request.RunId), "/handoff")]);
    }

    private static ListedScreenshot Listed(string file, string caption) => ListedScreenshot.TryCreate(file, caption)!;

    private static PublishRequest Request(IReadOnlyList<SecretFinding> confirmedFindings) =>
        new(
            WorkerRunId.New(),
            IssueId,
            new Uri("https://github.com/owner/repo.git"),
            "ghp_token",
            BranchName.From("feat/42-add-retry"),
            new RunBase(CommitSha.From("1111111111111111111111111111111111111111"), RunBranchHead: null),
            new CommitIdentity("Foundry", "1+foundry@users.noreply.github.com"),
            new WorkerResourceLimitsSnapshot(2048, 2, 512),
            confirmedFindings);
}
