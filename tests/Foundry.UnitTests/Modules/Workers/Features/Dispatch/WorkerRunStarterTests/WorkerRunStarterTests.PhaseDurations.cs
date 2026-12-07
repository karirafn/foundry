using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.UnitTests.Fakes.Workers;

using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    private async Task<WorkerRun> ReadOnlyRunAsync()
    {
        _dbContext.ChangeTracker.Clear();
        return await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhenAnIssueRunStarts_ItRecordsItsPrepareTimeAndNoScanTime()
    {
        // Act
        await BuildHandler().HandleAsync(BuildEvent(), TestContext.Current.CancellationToken);

        // Assert
        ActiveRun run = (await ReadOnlyRunAsync()).ShouldBeOfType<ActiveRun>();
        run.ShouldSatisfyAllConditions(
            () => run.PrepareMs.ShouldNotBeNull(),
            () => run.DependencyScanMs.ShouldBeNull(),
            () => run.StartAttemptedAt.ShouldNotBeNull());
    }

    [Fact]
    public async Task WhenPrepareFails_TheFailedRunStillRecordsItsPrepareTime()
    {
        // Arrange
        FailureReason reason = new FailureReason.WorkerBootstrapFailed("FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=gone");
        ClaimedRunPipeline sut = BuildHandler(publisher: new FakePublisher(new PrepareOutcome.Failed(reason)));

        // Act
        await sut.HandleAsync(BuildEvent(), TestContext.Current.CancellationToken);

        // Assert
        FailedRun run = (await ReadOnlyRunAsync()).ShouldBeOfType<FailedRun>();
        run.ShouldSatisfyAllConditions(
            () => run.PrepareMs.ShouldNotBeNull(),
            () => run.StartAttemptedAt.ShouldNotBeNull(),
            () => run.StartedAt.ShouldBeNull());
    }

    [Fact]
    public async Task WhenAPostmortemStarts_ItRecordsItsPrepareTime()
    {
        // Act
        await BuildHandler(roleCatalog: PostmortemCatalog())
            .StartPostmortemAsync(FinishedIssue(), TestContext.Current.CancellationToken);

        // Assert
        (await ReadOnlyRunAsync()).PrepareMs.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenAPostmortemsPrepareFails_TheFailedRunStillRecordsItsPrepareTime()
    {
        // Arrange
        FailureReason reason = new FailureReason.ProviderUnreachable("timed out");

        // Act
        await BuildHandler(publisher: new FakePublisher(new PrepareOutcome.Failed(reason)), roleCatalog: PostmortemCatalog())
            .StartPostmortemAsync(FinishedIssue(), TestContext.Current.CancellationToken);

        // Assert
        (await ReadOnlyRunAsync()).ShouldBeOfType<FailedRun>().PrepareMs.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenARetrospectivesAuditPrepareFails_TheFailedRunStillRecordsItsPrepareTime()
    {
        // Arrange
        FakePublisher publisher = new()
        {
            AuditOutcome = new AuditPrepareOutcome.Failed(new FailureReason.ContainerError("publisher exited 1")),
        };

        // Act
        await RetrospectivePipeline(Input(new RetrospectiveSource.Unavailable(SourceUnavailableReasons.RepositoryUnset)), publisher)
            .StartRetrospectiveAsync(RetrospectiveAuditId, RunningCommit, TestContext.Current.CancellationToken);

        // Assert
        (await ReadOnlyRunAsync()).ShouldBeOfType<FailedRun>().PrepareMs.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenAReviewChangesNoDependencyManifest_ItRecordsNoScanTime()
    {
        // Act
        await BuildReviewHandler().HandleAsync(BuildReviewEvent(), TestContext.Current.CancellationToken);

        // Assert
        (await ReadActiveRunAsync()).DependencyScanMs.ShouldBeNull();
    }

    [Fact]
    public async Task WhenAReviewScansItsDependencies_ItRecordsTheScanTime()
    {
        // Arrange
        ClaimedRunPipeline sut = BuildReviewHandler(
            publisher: new FakePublisher(reviewPacket: ManifestReviewPacket),
            dependencyScanner: new FakeDependencyScanner());

        // Act
        await sut.HandleAsync(BuildReviewEvent(), TestContext.Current.CancellationToken);

        // Assert
        (await ReadActiveRunAsync()).DependencyScanMs.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenTheDependencyScanThrows_ItStillRecordsTheScanTime()
    {
        // Arrange
        ClaimedRunPipeline sut = BuildReviewHandler(
            publisher: new FakePublisher(reviewPacket: ManifestReviewPacket),
            dependencyScanner: new FakeDependencyScanner(throws: new InvalidOperationException("docker is gone")));

        // Act
        await sut.HandleAsync(BuildReviewEvent(), TestContext.Current.CancellationToken);

        // Assert
        (await ReadActiveRunAsync()).DependencyScanMs.ShouldNotBeNull();
    }
}
