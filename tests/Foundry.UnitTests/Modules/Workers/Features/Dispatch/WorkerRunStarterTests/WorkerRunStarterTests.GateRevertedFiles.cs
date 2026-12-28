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

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    private const string FontPath = "src/fonts/brand.woff2";
    private const string DumpPath = "data/dump.sql";

    // An implement run of the issue whose publish the Diff gate reverted <files> in, completed as production stores it.
    private async Task SeedRevertingRunAsync(IssueId issueId, DateTimeOffset exitedAt, params RevertedFile[] files)
    {
        BranchName branch = BranchName.From("feat/42-test-issue");
        PublishingRun publishing = StartingRun.Begin(issueId, WorkerRunId.New())
            .Activate(ContainerId.From("earlier-implement"), branch, MonitoredRepositoryId.New())
            .BeginPublishing(
                new RunExit(0, OomKilled: false, RunStopReason.Exited, exitedAt),
                containerOutput: null,
                RunVerdict.Done([]),
                pullRequestText: null);
        publishing.RecordPublished(
            new PublishResult.Published(CommitSha.From("4b825dc642cb6eb9a060e54bf8d69288fbee4904"), 1, ["feat: add font"], files, []),
            exitedAt);
        _dbContext.Set<WorkerRun>().Add(publishing.Complete(0, branch, pullRequestUrl: null));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
    }

    [Fact]
    public async Task WhenARevisionStartsForAnIssueWithGateRevertedPaths_ItsPromptListsEachPathWithItsNewestReason()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await SeedRevertingRunAsync(
            issueId,
            DescribedRunExitedAt,
            new RevertedFile(FontPath, RevertedFileReason.Oversized, 6_000_000),
            new RevertedFile(DumpPath, RevertedFileReason.Oversized, 9_000_000));
        await SeedRevertingRunAsync(
            issueId,
            DescribedRunExitedAt.AddHours(1),
            new RevertedFile(FontPath, RevertedFileReason.Binary, 48_213));
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildHandler(orchestrator: orchestrator);

        // Act
        await sut.HandleAsync(
            BuildEvent(issueId: issueId, context: InputProvidedRevision(), gateRevertedPaths: [FontPath, DumpPath]),
            TestContext.Current.CancellationToken);

        // Assert
        orchestrator.LastSpec.ShouldNotBeNull().SystemPrompt().ShouldContain(
            SystemPromptBuilder.GateRevertedFilesHeading + "\n\n"
            + SystemPromptBuilder.GateRevertedFilesUseText + "\n\n"
            + $"- {FontPath} (binary)\n"
            + $"- {DumpPath} (larger than 5 MiB)");
    }

    [Fact]
    public async Task WhenARevisionStartsForAnIssueWithNoGateRevertedPaths_ItsPromptListsNoneFromEarlierRuns()
    {
        // Arrange
        IssueId issueId = IssueId.New();
        await SeedRevertingRunAsync(issueId, DescribedRunExitedAt, new RevertedFile(FontPath, RevertedFileReason.Binary, 48_213));
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildHandler(orchestrator: orchestrator);

        // Act
        await sut.HandleAsync(
            BuildEvent(issueId: issueId, context: InputProvidedRevision(), gateRevertedPaths: []),
            TestContext.Current.CancellationToken);

        // Assert
        orchestrator.LastSpec.ShouldNotBeNull().SystemPrompt().ShouldNotContain(SystemPromptBuilder.GateRevertedFilesHeading);
    }
}
