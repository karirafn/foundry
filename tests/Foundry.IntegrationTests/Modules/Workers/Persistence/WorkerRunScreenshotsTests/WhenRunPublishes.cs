using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Workers.Persistence.WorkerRunScreenshotsTests;

public sealed class WhenRunPublishes : IAsyncDisposable
{
    private static readonly BranchName Branch = BranchName.From("feat/42-add-page");

    private static readonly ScreenshotUrl AfterUrl = ScreenshotUrl.TryCreate("https://github.com/user-attachments/assets/0c1d2e3f-after")!;

    private readonly FoundryWebAppFactory _factory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    private static ScreenshotFile File(string name) => ScreenshotFile.TryCreate(name)!;

    private static ScreenshotCaption Caption(string text) => ScreenshotCaption.TryCreate(text)!;

    private static PublishingRun ListingRun() =>
        StartingRun.Begin(IssueId.New(), WorkerRunId.New())
            .Activate(ContainerId.From("container-screenshots"), Branch, MonitoredRepositoryId.New())
            .BeginPublishing(
                new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow),
                containerOutput: null,
                RunVerdict.Done([]),
                new RunPullRequestText("Add page", null)
                {
                    Screenshots =
                    [
                        new ListedScreenshot(File("before.png"), Caption("Before — the page with ] and ( in it")),
                        new ListedScreenshot(File("after.png"), Caption("After")),
                    ],
                });

    [Fact]
    public async Task TheListedScreenshotsOfAnUnpublishedRunArePersisted()
    {
        // Act
        WorkerRun persisted = await RoundTripAsync(ListingRun());

        // Assert
        persisted.ShouldBeOfType<PublishingRun>().ListedScreenshots.ShouldBe(
        [
            new ListedScreenshot(File("before.png"), Caption("Before — the page with ] and ( in it")),
            new ListedScreenshot(File("after.png"), Caption("After")),
        ]);
    }

    [Fact]
    public async Task TheScreenshotSetIsPersistedOnTheCompletedRun()
    {
        // Arrange
        PublishingRun publishing = ListingRun();
        publishing.RecordPublished(
            new PublishResult.Published(CommitSha.From("3333333333333333333333333333333333333333"), 1, [], [], [])
            {
                Screenshots =
                [
                    new ScreenshotUpload.NotUploaded(File("before.png"), ScreenshotUploadError.TooLarge),
                    new ScreenshotUpload.Uploaded(File("after.png"), AfterUrl),
                ],
            },
            DateTimeOffset.UtcNow);

        // Act
        WorkerRun persisted = await RoundTripAsync(publishing.Complete(0, Branch, pullRequestUrl: null));

        // Assert
        persisted.ShouldBeOfType<CompletedRun>().Screenshots.ShouldBe(
        [
            new Screenshot.NotAttached(File("before.png"), Caption("Before — the page with ] and ( in it"), ScreenshotUploadError.TooLarge),
            new Screenshot.Attached(File("after.png"), Caption("After"), AfterUrl),
        ]);
    }

    [Fact]
    public async Task ARunThatListedNoScreenshotsReadsAnEmptySet()
    {
        // Arrange
        CompletedRun completed = StartingRun.Begin(IssueId.New(), WorkerRunId.New())
            .Activate(ContainerId.From("container-no-screenshots"), Branch, MonitoredRepositoryId.New())
            .Complete(0, Branch, pullRequestUrl: null);

        // Act
        WorkerRun persisted = await RoundTripAsync(completed);

        // Assert
        persisted.Screenshots.ShouldBeEmpty();
    }

    private async Task<WorkerRun> RoundTripAsync(WorkerRun run)
    {
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            dbContext.Set<WorkerRun>().Add(run);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            return await dbContext.Set<WorkerRun>()
                .AsNoTracking()
                .SingleAsync(persisted => persisted.Id == run.Id, TestContext.Current.CancellationToken);
        }
    }
}
