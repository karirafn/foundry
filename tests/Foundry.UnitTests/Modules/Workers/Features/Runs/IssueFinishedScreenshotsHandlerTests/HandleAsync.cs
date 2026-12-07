using System.Net;

using Docker.DotNet;

using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Workers.Features.Runs;
using Foundry.Modules.Workers.Infrastructure;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Runs.IssueFinishedScreenshotsHandlerTests;

public sealed class HandleAsync
{
    private static IssueFinishedScreenshotsHandler BuildSut(FakeDockerContainerRuntime runtime) =>
        new(new DockerWorkerOrchestrator(runtime));

    private static IssueFinished Finished(Guid issueId, string outcome, bool pullRequestMerged) =>
        new(issueId, outcome, Guid.NewGuid(), pullRequestMerged);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhenTheIssueCompletes_RemovesItsScreenshotVolumeWhetherMergedOrClosed(bool pullRequestMerged)
    {
        // Arrange
        Guid issueId = Guid.NewGuid();
        FakeDockerContainerRuntime runtime = new();

        // Act
        await BuildSut(runtime).HandleAsync(
            Finished(issueId, IssueFinished.CompletedOutcome, pullRequestMerged),
            TestContext.Current.CancellationToken);

        // Assert
        runtime.AllRemovedVolumeNames.ShouldBe([$"foundry-screenshots-{issueId}"]);
    }

    [Fact]
    public async Task WhenTheIssueFails_KeepsItsScreenshotVolumeForAReviewAfterARetry()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new();

        // Act
        await BuildSut(runtime).HandleAsync(
            Finished(Guid.NewGuid(), IssueFinished.FailedOutcome, pullRequestMerged: false),
            TestContext.Current.CancellationToken);

        // Assert
        runtime.AllRemovedVolumeNames.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenDockerFailsToRemoveTheVolume_ThrowsSoTheOutboxRetries()
    {
        // Arrange
        DockerApiException failure = new(HttpStatusCode.Conflict, "volume is in use");
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime().WithRemoveVolumeThrowing(failure);

        // Act
        Task act = BuildSut(runtime).HandleAsync(
            Finished(Guid.NewGuid(), IssueFinished.CompletedOutcome, pullRequestMerged: true),
            TestContext.Current.CancellationToken);

        // Assert
        (await Should.ThrowAsync<DockerApiException>(act)).ShouldBeSameAs(failure);
    }
}
