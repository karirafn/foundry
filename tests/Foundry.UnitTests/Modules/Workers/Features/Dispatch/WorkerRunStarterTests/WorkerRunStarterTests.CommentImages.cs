using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Docker;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    private const string CommentImage = "https://github.com/user-attachments/assets/5e1f";
    private static readonly byte[] CommentImagePng = [0x89, 0x50, 0x4E, 0x47];
    private static readonly ReviewComment ImageReviewComment = new($"The header overlaps: ![shot]({CommentImage})");

    private static IssueClaimed ImageRevisionEvent() =>
        BuildEvent(
            branchName: "feat/42-fix",
            context: new DispatchContext.Revision(
                "feat/42-fix",
                "https://github.com/owner/repo/pull/10",
                new RevisionTrigger.ReviewFeedback([ImageReviewComment], 0, null)));

    private async Task<WorkerContainerSpec> StartRevisionAsync(StubReviewImageQueries images)
    {
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        await BuildHandler(orchestrator: orchestrator, reviewImageQueries: images)
            .HandleAsync(ImageRevisionEvent(), TestContext.Current.CancellationToken);
        return orchestrator.LastSpec.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenARevisionCommentHasAnUploadedImage_TheImageFileIsInTheRunsWorkspace()
    {
        // Arrange
        StubReviewImageQueries images = new StubReviewImageQueries().WithImage(CommentImage, ReviewImageFormat.Png, CommentImagePng);

        // Act
        WorkerContainerSpec spec = await StartRevisionAsync(images);

        // Assert
        ContainerFile.Bytes file = spec.Files.OfType<ContainerFile.Bytes>().ShouldHaveSingleItem();
        file.ShouldSatisfyAllConditions(
            () => file.Path.ShouldBe("/handoff/in/images/1.png"),
            () => file.Content.ToArray().ShouldBe(CommentImagePng));
    }

    [Fact]
    public async Task WhenARevisionCommentHasAnUploadedImage_ThePromptNamesItsLocalPathBesideTheComment()
    {
        // Arrange
        StubReviewImageQueries images = new StubReviewImageQueries().WithImage(CommentImage, ReviewImageFormat.Png, CommentImagePng);

        // Act
        WorkerContainerSpec spec = await StartRevisionAsync(images);

        // Assert
        spec.EnvironmentVariables["SYSTEM_PROMPT"].ShouldContain(
            $"- The header overlaps: ![shot]({CommentImage})\n  Image: /handoff/in/images/1.png (from {CommentImage})");
    }

    [Fact]
    public async Task WhenTheImageDownloadFails_ThePromptSaysItCouldNotBeFetchedAndTheRunStarts()
    {
        // Arrange
        StubReviewImageQueries images = new StubReviewImageQueries().WithFailedImage(CommentImage, "no answer within 30 seconds");

        // Act
        WorkerContainerSpec spec = await StartRevisionAsync(images);

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables["SYSTEM_PROMPT"].ShouldContain(
                $"Image {CommentImage} could not be fetched: no answer within 30 seconds"),
            () => spec.Files.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenTheRepositoryCannotBeRead_ThePromptSaysEachImageCouldNotBeFetched()
    {
        // Arrange
        StubReviewImageQueries images = new StubReviewImageQueries()
            .WithFailure(new Error("PostExitProviderQueries.CredentialNotFound", "No credential covers the repository."));

        // Act
        WorkerContainerSpec spec = await StartRevisionAsync(images);

        // Assert
        spec.EnvironmentVariables["SYSTEM_PROMPT"].ShouldContain(
            $"Image {CommentImage} could not be fetched: No credential covers the repository.");
    }

    [Fact]
    public async Task WhenARevisionCommentHasNoImage_NoDownloadIsRequested()
    {
        // Arrange
        StubReviewImageQueries images = new();
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        IssueClaimed @event = BuildEvent(
            branchName: "feat/42-fix",
            context: new DispatchContext.Revision(
                "feat/42-fix",
                "https://github.com/owner/repo/pull/10",
                new RevisionTrigger.ReviewFeedback([new ReviewComment("Rename it.")], 0, null)));

        // Act
        await BuildHandler(orchestrator: orchestrator, reviewImageQueries: images)
            .HandleAsync(@event, TestContext.Current.CancellationToken);

        // Assert
        images.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenAReviewFollowsARevisionOfAnImageComment_TheReviewGetsTheImageInItsReviewDirectory()
    {
        // Arrange
        StubReviewImageQueries images = new StubReviewImageQueries().WithImage(CommentImage, ReviewImageFormat.Png, CommentImagePng);
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildReviewHandler(orchestrator: orchestrator, reviewImageQueries: images);
        IssueClaimed review = BuildReviewEvent();
        IssueClaimed withLog = review with
        {
            Dispatch = review.Dispatch with
            {
                Clarifications = [Clarification.Request([ImageReviewComment], 0, DateTimeOffset.UtcNow)],
            },
        };

        // Act
        await sut.HandleAsync(withLog, TestContext.Current.CancellationToken);

        // Assert
        WorkerContainerSpec spec = orchestrator.LastSpec.ShouldNotBeNull();
        spec.ShouldSatisfyAllConditions(
            () => spec.Files.OfType<ContainerFile.Bytes>().ShouldHaveSingleItem().Path.ShouldBe("/handoff/in/review/images/1.png"),
            () => spec.EnvironmentVariables["SYSTEM_PROMPT"].ShouldContain(
                $"Image: /handoff/in/review/images/1.png (from {CommentImage})"));
    }
}
