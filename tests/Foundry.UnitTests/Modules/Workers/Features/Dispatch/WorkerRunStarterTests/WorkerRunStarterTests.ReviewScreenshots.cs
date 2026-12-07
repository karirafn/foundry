using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    private const string ScreenshotsSection = "### Screenshots";

    private static readonly DateTimeOffset ScreenshotRunExitedAt = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private static ListedScreenshot Shot(string file, string caption) => ListedScreenshot.TryCreate(file, caption)!;

    // An implement run of the issue that listed <listed> and had <attached> uploaded, published and completed, as
    // production records its Screenshot Set.
    private async Task SeedPublishedRunAsync(IssueId issueId, IReadOnlyList<ListedScreenshot> listed, params string[] attached)
    {
        StartingRun starting = StartingRun.Begin(issueId, WorkerRunId.New());
        starting.RecordPreparedBase(
            new RunBase(CommitSha.From("1111111111111111111111111111111111111111"), RunBranchHead: null),
            MonitoredRepositoryId.New());
        BranchName branch = BranchName.From("feat/42-test-issue");
        PublishingRun publishing = starting
            .Activate(ContainerId.From("earlier-implement"), branch, MonitoredRepositoryId.New())
            .BeginPublishing(
                new RunExit(0, OomKilled: false, RunStopReason.Exited, ScreenshotRunExitedAt),
                containerOutput: null,
                RunVerdict.Done([]),
                new RunPullRequestText("Add page", null) { Screenshots = listed });
        publishing.RecordPublished(
            new PublishResult.Published(CommitSha.From("3333333333333333333333333333333333333333"), 1, [], [], [])
            {
                Screenshots =
                [
                    .. listed.Select(entry => attached.Contains(entry.File.Value)
                        ? (ScreenshotUpload)new ScreenshotUpload.Uploaded(
                            entry.File,
                            ScreenshotUrl.TryCreate($"https://github.com/user-attachments/assets/{entry.File.Value}")!)
                        : new ScreenshotUpload.NotUploaded(entry.File, ScreenshotUploadError.Forbidden)),
                ],
            },
            ScreenshotRunExitedAt);
        _dbContext.Set<WorkerRun>().Add(publishing.Complete(0, branch, pullRequestUrl: null));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
    }

    private async Task<WorkerContainerSpec> StartReviewAsync(IssueId issueId, bool screenshotsVolumeExists)
    {
        StubWorkerOrchestrator orchestrator = new(succeeds: true) { ScreenshotsVolumeExists = screenshotsVolumeExists };
        ClaimedRunPipeline sut = BuildReviewHandler(orchestrator: orchestrator);

        await sut.HandleAsync(
            BuildEvent(issueId: issueId, context: ReviewContext(), withoutBranch: true),
            TestContext.Current.CancellationToken);

        return orchestrator.LastSpec.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenTheIssuesScreenshotVolumeExists_TheReviewMountsItReadOnlyAndListsTheAttachedImages()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await SeedPublishedRunAsync(
            issueId,
            [Shot("before.png", "Before"), Shot("failed.png", "Not attached"), Shot("after.png", "After <wide>")],
            "before.png",
            "after.png");

        // Act
        WorkerContainerSpec spec = await StartReviewAsync(issueId, screenshotsVolumeExists: true);

        // Assert
        string systemPrompt = spec.EnvironmentVariables["SYSTEM_PROMPT"];
        spec.ShouldSatisfyAllConditions(
            () => spec.VolumeMounts.ShouldContain(
                new VolumeMount($"foundry-screenshots-{issueId.Value}", "/handoff/in/review/screenshots", ReadOnly: true)),
            () => systemPrompt.ShouldContain("<screenshots>\nbefore.png: Before\nafter.png: After &lt;wide&gt;\n</screenshots>"),
            () => systemPrompt.ShouldNotContain("failed.png"));
    }

    [Fact]
    public async Task WhenSeveralRunsAttachedImages_TheReviewListsTheLatestSetOnly()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await SeedPublishedRunAsync(issueId, [Shot("old.png", "Old")], "old.png");
        await SeedPublishedRunAsync(issueId, [Shot("new.png", "New")], "new.png");

        // Act
        WorkerContainerSpec spec = await StartReviewAsync(issueId, screenshotsVolumeExists: true);

        // Assert
        spec.EnvironmentVariables["SYSTEM_PROMPT"].ShouldContain("<screenshots>\nnew.png: New\n</screenshots>");
    }

    [Fact]
    public async Task WhenTheIssueHasNoScreenshotVolume_TheReviewGetsNeitherTheMountNorTheList()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await SeedPublishedRunAsync(issueId, [Shot("after.png", "After")], "after.png");

        // Act
        WorkerContainerSpec spec = await StartReviewAsync(issueId, screenshotsVolumeExists: false);

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.VolumeMounts.ShouldNotContain(mount => mount.ContainerPath == "/handoff/in/review/screenshots"),
            () => spec.EnvironmentVariables["SYSTEM_PROMPT"].ShouldNotContain(ScreenshotsSection));
    }

    [Fact]
    public async Task WhenNoRunOfTheIssueAttachedAnImage_TheReviewGetsNeitherTheMountNorTheList()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await SeedPublishedRunAsync(issueId, [Shot("after.png", "After")]);
        await SeedPublishedRunAsync(IssueId.New(), [Shot("other.png", "Another issue")], "other.png");

        // Act
        WorkerContainerSpec spec = await StartReviewAsync(issueId, screenshotsVolumeExists: true);

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.VolumeMounts.ShouldNotContain(mount => mount.ContainerPath == "/handoff/in/review/screenshots"),
            () => spec.EnvironmentVariables["SYSTEM_PROMPT"].ShouldNotContain(ScreenshotsSection));
    }
}
