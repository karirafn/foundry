using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.Entities.States.PublishingRunTests;

public sealed class RecordPublishedScreenshots
{
    private static readonly CommitSha Head = CommitSha.From("3333333333333333333333333333333333333333");

    private static readonly ScreenshotUrl Url = ScreenshotUrl.TryCreate("https://github.com/user-attachments/assets/1")!;

    private static ScreenshotFile File(string name) => ScreenshotFile.TryCreate(name)!;

    private static ScreenshotCaption Caption(string text) => ScreenshotCaption.TryCreate(text)!;

    private static PublishingRun ListingRun() =>
        PublishingRunFixture.ActiveRun().BeginPublishing(
            new RunExit(0, OomKilled: false, RunStopReason.Exited, PublishingRunFixture.ExitedAt),
            containerOutput: null,
            RunVerdict.Done([]),
            new RunPullRequestText("Add page", null)
            {
                Screenshots = [new ListedScreenshot(File("before.png"), Caption("Before")), new ListedScreenshot(File("after.png"), Caption("After"))],
            });

    [Fact]
    public void APublishedResult_JoinsEachUploadToItsCaptionAsTheScreenshotSet()
    {
        // Arrange
        PublishingRun run = ListingRun();

        // Act
        run.RecordPublished(
            new PublishResult.Published(Head, 1, [], [], [])
            {
                Screenshots =
                [
                    new ScreenshotUpload.NotUploaded(File("before.png"), ScreenshotUploadError.Forbidden),
                    new ScreenshotUpload.Uploaded(File("after.png"), Url),
                ],
            },
            PublishingRunFixture.ExitedAt);

        // Assert
        run.Screenshots.ShouldBe(
        [
            new Screenshot.NotAttached(File("before.png"), Caption("Before"), ScreenshotUploadError.Forbidden),
            new Screenshot.Attached(File("after.png"), Caption("After"), Url),
        ]);
    }

    [Fact]
    public void ADivergedResult_RecordsNoScreenshotSet()
    {
        // Arrange
        PublishingRun run = ListingRun();

        // Act
        run.RecordPublished(
            new PublishResult.Diverged(
                PublishingRunFixture.Branch,
                BranchName.From("feat/42-add-retry-run-1"),
                Head,
                BranchDivergenceReason.BranchMoved,
                [],
                []),
            PublishingRunFixture.ExitedAt);

        // Assert
        run.Screenshots.ShouldBeEmpty();
    }

    [Fact]
    public void TheListedScreenshots_SurviveAFailedPublishAndItsRetry()
    {
        // Arrange
        PublishingRun run = ListingRun();

        // Act
        PublishingRun retried = run.FailPublish("down", transient: true, PublishingRunFixture.ExitedAt)
            .RetryPublish(PublishingRunFixture.ExitedAt.AddMinutes(5));

        // Assert
        retried.ListedScreenshots.Select(entry => entry.File.Value).ShouldBe(["before.png", "after.png"]);
    }

    [Fact]
    public void TheScreenshotSet_IsCarriedIntoTheCompletedRun()
    {
        // Arrange
        PublishingRun run = ListingRun();
        run.RecordPublished(
            new PublishResult.Published(Head, 1, [], [], [])
            {
                Screenshots = [new ScreenshotUpload.Uploaded(File("after.png"), Url)],
            },
            PublishingRunFixture.ExitedAt);

        // Act
        CompletedRun completed = run.Complete(0, PublishingRunFixture.Branch, pullRequestUrl: null);

        // Assert
        completed.Screenshots.Select(entry => entry.File.Value).ShouldBe(["before.png", "after.png"]);
    }
}
