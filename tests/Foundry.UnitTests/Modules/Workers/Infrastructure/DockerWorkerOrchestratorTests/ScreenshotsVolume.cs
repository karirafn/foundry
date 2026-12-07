using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Infrastructure;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Infrastructure.DockerWorkerOrchestratorTests;

public sealed class ScreenshotsVolume
{
    private static IReadOnlyDictionary<string, string> IssueLabels(IssueId issueId) =>
        new Dictionary<string, string> { ["foundry.managed"] = "true", ["foundry.issue-id"] = issueId.Value.ToString() };

    [Fact]
    public async Task WhenTheIssuesVolumeIsListedByTheIssueLabel_ItExists()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        IssueId otherIssueId = IssueId.New();
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime().WithVolumeListResponse(
        [
            ($"foundry-screenshots-{otherIssueId.Value}", IssueLabels(otherIssueId)),
            ($"foundry-screenshots-{issueId.Value}", IssueLabels(issueId)),
        ]);

        // Act
        bool exists = await new DockerWorkerOrchestrator(runtime).ScreenshotsVolumeExistsAsync(issueId, CancellationToken.None);

        // Assert
        exists.ShouldBeTrue();
        runtime.LastListVolumesByLabelKey.ShouldBe("foundry.issue-id");
    }

    [Fact]
    public async Task WhenOnlyAnotherIssuesVolumeIsListed_ItDoesNotExist()
    {
        // Arrange
        IssueId otherIssueId = IssueId.New();
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime().WithVolumeListResponse(
            [($"foundry-screenshots-{otherIssueId.Value}", IssueLabels(otherIssueId))]);

        // Act
        bool exists = await new DockerWorkerOrchestrator(runtime).ScreenshotsVolumeExistsAsync(IssueId.New(), CancellationToken.None);

        // Assert
        exists.ShouldBeFalse();
    }

    [Fact]
    public async Task Removal_RemovesTheIssuesVolumeByName()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        FakeDockerContainerRuntime runtime = new();

        // Act
        await new DockerWorkerOrchestrator(runtime).RemoveScreenshotsVolumeAsync(issueId, CancellationToken.None);

        // Assert
        runtime.AllRemovedVolumeNames.ShouldBe([$"foundry-screenshots-{issueId.Value}"]);
    }
}
