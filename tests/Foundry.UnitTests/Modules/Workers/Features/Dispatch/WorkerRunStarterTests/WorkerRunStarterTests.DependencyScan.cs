using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.DependencyScan;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;

using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    private static readonly ReviewPacketFacts ManifestReviewPacket = new(
        [
            new ChangedPath(ChangeStatus.Modified, "src/Retry.cs"),
            new ChangedPath(ChangeStatus.Modified, "Directory.Packages.props"),
        ],
        PatchId.From(ReviewPatchId));

    private async Task<ActiveRun> ReadActiveRunAsync()
    {
        _dbContext.ChangeTracker.Clear();
        return (await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<ActiveRun>();
    }

    [Fact]
    public async Task WhenTheReviewChangesNoDependencyManifest_NoScanRunsAndEveryToolIsUnchanged()
    {
        // Arrange
        FakeDependencyScanner scanner = new();
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildReviewHandler(orchestrator: orchestrator, dependencyScanner: scanner);

        // Act
        await sut.HandleAsync(BuildReviewEvent(), TestContext.Current.CancellationToken);

        // Assert
        DependencyScanFacts scan = (await ReadActiveRunAsync()).SuppliedReviewFacts.ShouldNotBeNull().DependencyScan.ShouldNotBeNull();
        scan.ShouldSatisfyAllConditions(
            () => scanner.Requests.ShouldBeEmpty(),
            () => scan.ShouldBe(DependencyScanFacts.Unchanged()),
            () => orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables["SYSTEM_PROMPT"]
                .ShouldContain("- dotnet: unchanged (no dependency manifest changed)"));
    }

    [Fact]
    public async Task WhenTheReviewChangesADependencyManifest_TheScanRunsForTheReviewedCommitBeforeTheWorkerStarts()
    {
        // Arrange
        WorkerRunId runId = WorkerRunId.New();
        FakeDependencyScanner scanner = new();
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        StubRepositoryDispatchQueries dispatchQueries = new(PackageSourceDispatchInfo())
        {
            WorkerNuGetConfig = new WorkerNuGetConfig("<configuration />", ProxyBaseUrl),
        };
        ClaimedRunPipeline sut = BuildHandler(
            orchestrator: orchestrator,
            publisher: new FakePublisher(reviewPacket: ManifestReviewPacket),
            roleCatalog: new StubWorkerRoleCatalogStore(CatalogWithRestricted(Foundry.Modules.Workers.Domain.ValueObjects.WorkerRole.Review)),
            issueContentQueries: ReviewContentQueries(),
            settingsQueries: new StubGlobalSettingsQueries(imageTag: "foundry-worker:scan"),
            hostEntryResolver: new StubWorkerHostEntryResolver("host.docker.internal:192.168.65.254"),
            repositoryDispatchQueries: dispatchQueries,
            dependencyScanner: scanner);

        // Act
        await sut.HandleAsync(
            BuildEvent(workerRunId: runId, context: ReviewContext(), withoutBranch: true),
            TestContext.Current.CancellationToken);

        // Assert
        DependencyScanRequest request = scanner.Requests.ShouldHaveSingleItem();
        request.ShouldSatisfyAllConditions(
            () => request.RunId.ShouldBe(runId),
            () => request.ImageTag.ShouldBe("foundry-worker:scan"),
            () => request.ReviewCommit.ShouldBe(CommitSha.From(ReviewedCommitSha)),
            () => request.DefaultBranchHead.ShouldBe(FakePublisher.DefaultBranchHead),
            () => request.ExtraHostEntry.ShouldBe("host.docker.internal:192.168.65.254"),
            () => request.NuGetConfig.ShouldBe(new WorkerNuGetConfig("<configuration />", ProxyBaseUrl)),
            () => request.SourceToken.Value.ShouldBe(dispatchQueries.RequestedRunSourceTokens.Distinct().ShouldHaveSingleItem()));
    }

    [Fact]
    public async Task WhenTheScanIntroducesAFinding_TheRunRecordsItAndThePromptListsIt()
    {
        // Arrange
        DependencyScanFacts facts = DependencyScanFacts.Derive(
        [
            ToolScanReport.FromCommits(
                DependencyScanTool.Dotnet,
                ScanStatus.Scanned,
                [],
                ScanStatus.Scanned,
                [new ScanFinding(DependencyScanTool.Dotnet, "Newtonsoft.Json", "12.0.1", ScanSeverity.High, "https://github.com/advisories/GHSA-5crp-9r3c-p9vr", "src/App/App.csproj")]),
        ]);
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildReviewHandler(
            orchestrator: orchestrator,
            publisher: new FakePublisher(reviewPacket: ManifestReviewPacket),
            dependencyScanner: new FakeDependencyScanner(facts));

        // Act
        await sut.HandleAsync(BuildReviewEvent(), TestContext.Current.CancellationToken);

        // Assert
        (await ReadActiveRunAsync()).SuppliedReviewFacts.ShouldNotBeNull().DependencyScan.ShouldBe(facts);
        orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables["SYSTEM_PROMPT"]
            .ShouldContain("SF1: High Newtonsoft.Json 12.0.1 https://github.com/advisories/GHSA-5crp-9r3c-p9vr in src/App/App.csproj");
    }

    [Fact]
    public async Task WhenTheScanThrows_TheReviewStillStartsWithTheScanFailed()
    {
        // Arrange
        ClaimedRunPipeline sut = BuildReviewHandler(
            publisher: new FakePublisher(reviewPacket: ManifestReviewPacket),
            dependencyScanner: new FakeDependencyScanner(throws: new InvalidOperationException("docker is gone")));

        // Act
        await sut.HandleAsync(BuildReviewEvent(), TestContext.Current.CancellationToken);

        // Assert
        DependencyScanFacts scan = (await ReadActiveRunAsync()).SuppliedReviewFacts.ShouldNotBeNull().DependencyScan.ShouldNotBeNull();
        scan.Tools.ShouldBe(
        [
            new ToolScanStatus(DependencyScanTool.Dotnet, ScanStatus.Failed(ScanFailureReason.ToolError)),
            new ToolScanStatus(DependencyScanTool.Npm, ScanStatus.Failed(ScanFailureReason.ToolError)),
        ]);
    }
}
