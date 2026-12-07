using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher.Publish;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.WebApi.Persistence;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publishing.WorkerRunPublisherTests;

public sealed partial class PublishAsync
{
    private static readonly ScreenshotUrl AfterUrl = ScreenshotUrl.TryCreate("https://github.com/user-attachments/assets/0c1d2e3f-after")!;

    [Fact]
    public async Task ARunListingScreenshots_AsksPublishToUploadThemToTheRepositoryApi()
    {
        // Arrange
        SeedScreenshotRun();
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(Head, 1, ["feat: add page"], [], []));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true));

        // Assert
        ScreenshotUploads uploads = publisher.PublishRequests.ShouldHaveSingleItem().Screenshots.ShouldNotBeNull();
        uploads.ShouldSatisfyAllConditions(
            () => uploads.Provider.ShouldBe(new WorkerProvider.GitHub()),
            () => uploads.RepositoryApiUrl.ShouldBe("https://api.github.com/repos/owner/repo"),
            () => uploads.Files.Select(file => file.Value).ShouldBe(["before.png", "after.png"]));
    }

    [Fact]
    public async Task ARunListingNoScreenshots_AsksForNoUpload()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(Head, 1, ["feat: add page"], [], []));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true));

        // Assert
        publisher.PublishRequests.ShouldHaveSingleItem().Screenshots.ShouldBeNull();
    }

    [Fact]
    public async Task TheOpenedPullRequest_ShowsTheAttachedScreenshotAndWarnsForTheOneNotAttached()
    {
        // Arrange
        SeedScreenshotRun();
        FakePublisher publisher = new FakePublisher().WithPublishResults(ScreenshotResult());

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true));

        // Assert
        string body = _commands.Opened.ShouldHaveSingleItem().Body;
        body.ShouldSatisfyAllConditions(
            () => body.ShouldContain("> - Screenshot `before.png` was not attached: forbidden"),
            () => body.ShouldContain("**Screenshots**\n\nAfter the change\n\n![after.png](https://github.com/user-attachments/assets/0c1d2e3f-after)"));
        (await LoadRunAsync()).Screenshots.Select(shot => shot.File.Value).ShouldBe(["before.png", "after.png"]);
    }

    [Fact]
    public async Task TheSummaryCommentOnAnOpenPullRequest_ShowsTheRunsScreenshots()
    {
        // Arrange
        SeedScreenshotRun();
        FakePublisher publisher = new FakePublisher().WithPublishResults(ScreenshotResult());

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(
            hasCommits: true,
            mergeRequest: new MergeRequestByBranch(MergeRequestPresence.Open, OpenPullRequestUrl)));

        // Assert
        _commands.Summaries.ShouldHaveSingleItem().Body
            .ShouldContain("![after.png](https://github.com/user-attachments/assets/0c1d2e3f-after)");
    }

    [Fact]
    public async Task ARunThatOwedScreenshotsAndListedNone_StillCompletesWithAWarningInItsSummary()
    {
        // Arrange
        SeedRunOwingScreenshots();
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(Head, 1, ["feat: add page"], [], []));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(
            hasCommits: true,
            mergeRequest: new MergeRequestByBranch(MergeRequestPresence.Open, OpenPullRequestUrl)));

        // Assert
        _commands.Summaries.ShouldHaveSingleItem().Body.ShouldContain("> - Screenshots were required but none were attached.");
        WorkerRun run = await LoadRunAsync();
        run.ShouldSatisfyAllConditions(
            () => run.ShouldBeOfType<CompletedRun>(),
            () => run.ScreenshotRequirement.ShouldBe(ScreenshotRequirement.Required));
    }

    [Fact]
    public async Task AChecksFixRunReplacingTheBody_KeepsTheEarlierRunsScreenshotSet()
    {
        // Arrange
        SeedEarlierRunWithScreenshots(EarlierBody);
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));

        // Act
        await PublishOnOpenPullRequestAsync(new StubIssueContentQueries(pullRequestDescription: Result<string>.Ok(EarlierBody)), issueRunKind: IssueSummary.ChecksFixRunKind);

        // Assert
        _commands.BodyUpdates.ShouldHaveSingleItem().Body
            .ShouldContain("**Screenshots**\n\nEarlier look\n\n![earlier.png](https://github.com/user-attachments/assets/0c1d2e3f-earlier)");
    }

    [Fact]
    public async Task AChecksFixRunsSummaryComment_ShowsNoImages()
    {
        // Arrange
        SeedEarlierRunWithScreenshots(EarlierBody);
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));

        // Act
        await PublishOnOpenPullRequestAsync(new StubIssueContentQueries(pullRequestDescription: Result<string>.Ok(EarlierBody)), issueRunKind: IssueSummary.ChecksFixRunKind);

        // Assert
        _commands.Summaries.ShouldHaveSingleItem().Body.ShouldNotContain("Screenshots");
    }

    [Fact]
    public async Task AReviewFixRunThatAttachedNewImages_ReplacesTheSetInTheBody()
    {
        // Arrange
        SeedEarlierRunWithScreenshots(EarlierBody);
        SeedScreenshotRun();
        FakePublisher publisher = new FakePublisher().WithPublishResults(ScreenshotResult());

        // Act
        await RunPublisherAsync(
            publisher,
            new StubPostExitProviderQueries(hasCommits: true, mergeRequest: new MergeRequestByBranch(MergeRequestPresence.Open, OpenPullRequestUrl)),
            IssueSummary.ReviewFixRunKind,
            contentQueries: new StubIssueContentQueries(pullRequestDescription: Result<string>.Ok(EarlierBody)));

        // Assert
        string body = _commands.BodyUpdates.ShouldHaveSingleItem().Body;
        body.ShouldSatisfyAllConditions(
            () => body.ShouldContain("![after.png]("),
            () => body.ShouldNotContain("earlier.png"));
    }

    [Fact]
    public async Task ABodyAPersonEdited_IsLeftAloneEvenWhenAnEarlierRunAttachedImages()
    {
        // Arrange
        SeedEarlierRunWithScreenshots(EarlierBody);
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));

        // Act
        await PublishOnOpenPullRequestAsync(new StubIssueContentQueries(pullRequestDescription: Result<string>.Ok(EarlierBody + "\n\nEdited by a person.")), issueRunKind: IssueSummary.ChecksFixRunKind);

        // Assert
        _commands.BodyUpdates.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnIssueWhoseRunsAttachedNoImages_RendersNoScreenshotsSection()
    {
        // Arrange
        SeedEarlierRun(Branch, EarlierBody);
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));

        // Act
        await PublishOnOpenPullRequestAsync(new StubIssueContentQueries(pullRequestDescription: Result<string>.Ok(EarlierBody)), issueRunKind: IssueSummary.ChecksFixRunKind);

        // Assert
        _commands.BodyUpdates.ShouldHaveSingleItem().Body.ShouldNotContain("Screenshots");
    }

    private void SeedEarlierRunWithScreenshots(string bodyWritten)
    {
        using FoundryDbContext db = CreateDbContext();
        StartingRun starting = StartingRun.Begin(_issueId, WorkerRunId.New());
        starting.RecordPreparedBase(Base, MonitoredRepositoryId.New());
        ActiveRun active = starting.Activate(ContainerId.From("container-0"), BranchName.From(Branch), _repositoryId);
        PublishingRun publishing = active.BeginPublishing(
            new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow),
            containerOutput: null,
            RunVerdict.Done([]),
            new RunPullRequestText("Add page", new RunPullRequestDescription(null, ["The first run's description."], [], [], null))
            {
                Screenshots = [ListedScreenshot.TryCreate("earlier.png", "Earlier look")!],
            });
        publishing.RecordPublished(
            new PublishResult.Published(Head, 1, ["feat: add page"], [], [])
            {
                Screenshots = [new ScreenshotUpload.Uploaded(
                    ScreenshotFile.TryCreate("earlier.png")!,
                    ScreenshotUrl.TryCreate("https://github.com/user-attachments/assets/0c1d2e3f-earlier")!)],
            },
            DateTimeOffset.UtcNow);
        publishing.RecordPullRequestBodyHash(PullRequestBodyHash.Hash(bodyWritten));
        db.Set<WorkerRun>().Add(publishing.Complete(0, BranchName.From(Branch), pullRequestUrl: null));
        db.SaveChanges();
    }

    private static PublishResult.Published ScreenshotResult() =>
        new(Head, 1, ["feat: add page"], [], [])
        {
            Screenshots =
            [
                new ScreenshotUpload.NotUploaded(ScreenshotFile.TryCreate("before.png")!, ScreenshotUploadError.Forbidden),
                new ScreenshotUpload.Uploaded(ScreenshotFile.TryCreate("after.png")!, AfterUrl),
            ],
        };

    private void SeedRunOwingScreenshots()
    {
        using FoundryDbContext db = CreateDbContext();
        StartingRun starting = StartingRun.Begin(_issueId, WorkerRunId.New());
        starting.RecordPreparedBase(Base, MonitoredRepositoryId.New());
        starting.RecordScreenshotRequirement(ScreenshotRequirement.Required);
        ActiveRun active = starting.Activate(ContainerId.From("container-1"), BranchName.From(Branch), _repositoryId);
        PublishingRun publishing = active.BeginPublishing(
            new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow),
            containerOutput: null,
            RunVerdict.Done([]),
            new RunPullRequestText("Add page", new RunPullRequestDescription(null, ["Adds the page."], ["dotnet test: passed."], [], null)));
        db.Set<WorkerRun>().Add(publishing);
        db.SaveChanges();
    }

    private void SeedScreenshotRun()
    {
        using FoundryDbContext db = CreateDbContext();
        StartingRun starting = StartingRun.Begin(_issueId, WorkerRunId.New());
        starting.RecordPreparedBase(Base, MonitoredRepositoryId.New());
        ActiveRun active = starting.Activate(ContainerId.From("container-1"), BranchName.From(Branch), _repositoryId);
        PublishingRun publishing = active.BeginPublishing(
            new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow),
            containerOutput: null,
            RunVerdict.Done([]),
            new RunPullRequestText("Add page", new RunPullRequestDescription(null, ["Adds the page."], ["dotnet test: passed."], [], null))
            {
                Screenshots =
                [
                    ListedScreenshot.TryCreate("before.png", "Before the change")!,
                    ListedScreenshot.TryCreate("after.png", "After the change")!,
                ],
            });
        db.Set<WorkerRun>().Add(publishing);
        db.SaveChanges();
    }
}
