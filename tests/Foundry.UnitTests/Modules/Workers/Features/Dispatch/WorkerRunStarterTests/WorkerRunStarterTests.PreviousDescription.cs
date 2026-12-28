using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;

using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    private static readonly DateTimeOffset DescribedRunExitedAt = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private static DispatchContext InputProvidedRevision() =>
        new DispatchContext.Revision("feat/42-test-issue", "https://github.com/owner/repo/pull/7", new RevisionTrigger.InputProvided());

    // An implement run of the issue that wrote <description>, published and completed, as production stores it.
    private async Task SeedDescribedRunAsync(IssueId issueId, RunPullRequestDescription description)
    {
        BranchName branch = BranchName.From("feat/42-test-issue");
        PublishingRun publishing = StartingRun.Begin(issueId, WorkerRunId.New())
            .Activate(ContainerId.From("earlier-implement"), branch, MonitoredRepositoryId.New())
            .BeginPublishing(
                new RunExit(0, OomKilled: false, RunStopReason.Exited, DescribedRunExitedAt),
                containerOutput: null,
                RunVerdict.Done([]),
                new RunPullRequestText("Add retry", description));
        publishing.RecordPublished(new PublishResult.NothingToPublish(), DescribedRunExitedAt);
        _dbContext.Set<WorkerRun>().Add(publishing.Complete(0, branch, pullRequestUrl: null));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
    }

    private static RunPullRequestDescription Described(string verification) =>
        new(Cause: null, Changes: ["Adds retry"], Verification: [verification], Attention: [], Notes: null);

    private async Task<(string Prompt, StubIssueContentQueries ContentQueries)> StartAsync(IssueId issueId, DispatchContext context)
    {
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        StubIssueContentQueries contentQueries = new();
        ClaimedRunPipeline sut = BuildHandler(orchestrator: orchestrator, issueContentQueries: contentQueries);

        await sut.HandleAsync(BuildEvent(issueId: issueId, context: context), TestContext.Current.CancellationToken);

        return (orchestrator.LastSpec.ShouldNotBeNull().SystemPrompt(), contentQueries);
    }

    [Fact]
    public async Task WhenARevisionStarts_ItsPromptShowsTheNewestStoredDescriptionWithoutReadingThePullRequest()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await SeedDescribedRunAsync(issueId, Described("Older contrast pairs measured"));
        await SeedDescribedRunAsync(issueId, Described("Newer contrast pairs measured"));
        await SeedDescribedRunAsync(IssueId.New(), Described("Another issue's pairs"));

        // Act
        (string prompt, StubIssueContentQueries contentQueries) = await StartAsync(issueId, InputProvidedRevision());

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain(SystemPromptBuilder.PreviousDescriptionHeading),
            () => prompt.ShouldContain("### Verification\n\n- Newer contrast pairs measured"),
            () => prompt.ShouldNotContain("Older contrast pairs measured"),
            () => prompt.ShouldNotContain("Another issue's pairs"),
            () => contentQueries.PullRequestRequests.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenTheNewestStoredDescriptionIsInvalid_TheRevisionPromptShowsNoneAndDoesNotFallBack()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await SeedDescribedRunAsync(issueId, Described("Older contrast pairs measured"));
        await SeedDescribedRunAsync(issueId, Described(new string('x', PullRequestDescription.ItemMaxLength + 1)));

        // Act
        (string prompt, _) = await StartAsync(issueId, InputProvidedRevision());

        // Assert
        prompt.ShouldNotContain(SystemPromptBuilder.PreviousDescriptionHeading);
    }

    [Fact]
    public async Task WhenAFreshRunStartsForAnIssueWithAStoredDescription_ItsPromptShowsNone()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await SeedDescribedRunAsync(issueId, Described("Contrast pairs measured"));

        // Act
        (string prompt, _) = await StartAsync(issueId, new DispatchContext.Fresh("feat/42-test-issue"));

        // Assert
        prompt.ShouldNotContain(SystemPromptBuilder.PreviousDescriptionHeading);
    }

    [Fact]
    public async Task WhenTheStoredDescriptionSaysWhyNoScreenshotsWereTaken_TheRevisionPromptShowsTheReason()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await SeedDescribedRunAsync(issueId, Described("Contrast pairs measured") with { ScreenshotsSkipped = "Chromium failed to start" });

        // Act
        (string prompt, _) = await StartAsync(issueId, InputProvidedRevision());

        // Assert
        prompt.ShouldContain("### Screenshots skipped\n\nChromium failed to start");
    }

    [Fact]
    public async Task WhenADescriptionWasStoredBeforeScreenshotsSkippedExisted_ItReadsAsHavingNone()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await SeedDescribedRunAsync(issueId, Described("Contrast pairs measured"));
        await _dbContext.Database.ExecuteSqlRawAsync(
            "UPDATE worker_runs SET pull_request_description = {0}",
            ["""{"cause":null,"changes":["Adds retry"],"verification":["Older draft measured"],"attention":[],"notes":null}"""],
            TestContext.Current.CancellationToken);

        // Act
        (string prompt, _) = await StartAsync(issueId, InputProvidedRevision());

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("### Verification\n\n- Older draft measured"),
            () => prompt.ShouldNotContain("### Screenshots skipped"));
    }
}
