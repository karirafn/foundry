using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Improvement;
using Foundry.UnitTests.Fakes.Workers;

using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    private const string VettingSuggestionJson =
        """{"title":"t","summary":"s","change":"c","acceptance_criteria":["a"],"target":"repository","evidence":[{"entry_id":"e1","definition":"d1"},{"entry_id":"e2","definition":"d2"}]}""";

    private const string VettingDismissalsJson = """[{"id":"x","title":"Old","state":"dismissed","reason":"No."}]""";

    private static readonly Guid VettedSuggestionId = Guid.Parse("3a4b5c6d-7e8f-4a0b-9c1d-2e3f4a5b6c7d");
    private static readonly Guid VettingRequestId = Guid.Parse("9d8c7b6a-5f4e-4d3c-8b2a-1f0e9d8c7b6a");

    private static StubWorkerRoleCatalogStore VettingCatalog()
    {
        WorkerRoleCatalog implementOnly = StubWorkerRoleCatalogStore.Catalog();
        WorkerRoleDefinition vetting = new(
            WorkerRole.Vetting,
            WorkerCapability.Restricted,
            new RolePlugin(WorkerRole.Vetting.Name, "Vets a suggestion.", [], []),
            "You vet one suggestion.",
            "Vet the suggestion.",
            VerdictSchema: null);

        return new StubWorkerRoleCatalogStore(implementOnly with
        {
            Content = implementOnly.Content! with { Roles = [.. implementOnly.Content!.Roles, vetting] },
        });
    }

    private static StubVettingInputQueries VettingInput(Guid? targetRepositoryId, string suggestionJson = VettingSuggestionJson) =>
        new(new VettingInput(Guid.Empty, Guid.Empty, 1, targetRepositoryId, suggestionJson, VettingDismissalsJson));

    private ClaimedRunPipeline VettingPipeline(
        StubVettingInputQueries input,
        FakePublisher publisher,
        StubWorkerOrchestrator? orchestrator = null,
        StubRepositoryDispatchQueries? repositoryDispatchQueries = null,
        FoundryRepositorySetting? foundryRepository = null) =>
        BuildHandler(
            orchestrator: orchestrator,
            publisher: publisher,
            roleCatalog: VettingCatalog(),
            repositoryDispatchQueries: repositoryDispatchQueries,
            settingsQueries: new StubGlobalSettingsQueries(foundryRepository: foundryRepository ?? new FoundryRepositorySetting.Monitored(FoundryRepositoryId)),
            vettingInputQueries: input);

    [Fact]
    public async Task WhenAVettingStarts_HandsThePublisherItsInputFilesTheSourceAndTheTarget()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true, containerId: "vetting-1");
        FakePublisher publisher = new()
        {
            AuditOutcome = new AuditPrepareOutcome.Prepared(
                new RetrospectiveSourceFacts(RunningCommit, ["src/A.cs"]),
                CommitNotOnRemote: false,
                new AuditTarget.Bundled(["src/App.cs"])),
        };

        // Act
        await VettingPipeline(VettingInput(Guid.NewGuid()), publisher, orchestrator)
            .StartVettingAsync(VettedSuggestionId, VettingRequestId, RunningCommit, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        ActiveRun run = (await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<ActiveRun>();
        AuditPrepareRequest request = publisher.AuditRequests.ShouldHaveSingleItem();
        IReadOnlyDictionary<string, string> env = orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables;
        run.ShouldSatisfyAllConditions(
            () => run.IssueId.ShouldBeNull(),
            () => run.SuggestionId.ShouldBe(VettedSuggestionId),
            () => run.VettingId.ShouldBe(VettingRequestId),
            () => run.SuppliedEvidenceIds.ShouldBe(["e1", "e2"]),
            () => run.SuppliedSource.ShouldNotBeNull().Commit.ShouldBe(RunningCommit),
            () => run.TargetUnavailableReason.ShouldBeNull(),
            () => request.Input.ShouldBe(new AuditInputFiles.Vetting(VettingSuggestionJson, VettingDismissalsJson)),
            () => request.Source.ShouldNotBeNull().Commit.Value.ShouldBe(RunningCommit),
            () => request.Target.ShouldNotBeNull().CloneUrl.ShouldBe(new Uri("https://github.com/owner/repo.git")),
            () => env["WORKER_ROLE"].ShouldBe("vetting"),
            () => env["WORKER_CAPABILITY"].ShouldBe("restricted"),
            () => env["RUN_SUBJECT"].ShouldBe("none"),
            () => env["SOURCE_COMMIT"].ShouldBe(RunningCommit),
            () => env.ShouldNotContainKey("GIT_PAT"),
            () => env.ShouldNotContainKey("TARGET_GIT_PAT"));
    }

    [Fact]
    public async Task WhenTheSuggestionTargetsFoundry_RequestsNoTarget()
    {
        // Arrange
        FakePublisher publisher = new();

        // Act
        await VettingPipeline(VettingInput(targetRepositoryId: null), publisher)
            .StartVettingAsync(VettedSuggestionId, VettingRequestId, RunningCommit, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        ActiveRun run = (await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<ActiveRun>();
        publisher.AuditRequests.ShouldHaveSingleItem().Target.ShouldBeNull();
        run.TargetUnavailableReason.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTheTargetRepositoryWasRemoved_StartsWithTheSourceOnlyAndRecordsTheReason()
    {
        // Arrange
        FakePublisher publisher = new();

        // Act
        await VettingPipeline(
                VettingInput(Guid.NewGuid()),
                publisher,
                repositoryDispatchQueries: new StubRepositoryDispatchQueries(info: null),
                foundryRepository: new FoundryRepositorySetting.Unset())
            .StartVettingAsync(VettedSuggestionId, VettingRequestId, RunningCommit, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        ActiveRun run = (await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<ActiveRun>();
        publisher.AuditRequests.ShouldHaveSingleItem().Target.ShouldBeNull();
        run.TargetUnavailableReason.ShouldBe("repository_removed");
    }

    [Fact]
    public async Task WhenTheTargetRepositoryHasNoToken_StartsWithoutItAndRecordsTheReason()
    {
        // Arrange
        FakePublisher publisher = new();

        // Act
        await VettingPipeline(
                VettingInput(Guid.NewGuid()),
                publisher,
                repositoryDispatchQueries: StubRepositoryDispatchQueries.WithToken(null),
                foundryRepository: new FoundryRepositorySetting.Unset())
            .StartVettingAsync(VettedSuggestionId, VettingRequestId, RunningCommit, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        ActiveRun run = (await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<ActiveRun>();
        publisher.AuditRequests.ShouldHaveSingleItem().Target.ShouldBeNull();
        run.TargetUnavailableReason.ShouldBe("no_git_pat");
    }

    [Fact]
    public async Task WhenThePublisherReportsTheTargetUnavailable_RecordsItsReason()
    {
        // Arrange
        FakePublisher publisher = new()
        {
            AuditOutcome = new AuditPrepareOutcome.Prepared(
                new RetrospectiveSourceFacts(RunningCommit, ["src/A.cs"]),
                CommitNotOnRemote: false,
                new AuditTarget.Unavailable("no_default_branch")),
        };

        // Act
        await VettingPipeline(VettingInput(Guid.NewGuid()), publisher)
            .StartVettingAsync(VettedSuggestionId, VettingRequestId, RunningCommit, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        ActiveRun run = (await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<ActiveRun>();
        run.TargetUnavailableReason.ShouldBe("no_default_branch");
    }

    [Fact]
    public async Task WhenTheFoundryRepositoryIsUnset_StartsWithNoSource()
    {
        // Arrange
        FakePublisher publisher = new();

        // Act
        await VettingPipeline(VettingInput(targetRepositoryId: null), publisher, foundryRepository: new FoundryRepositorySetting.Unset())
            .StartVettingAsync(VettedSuggestionId, VettingRequestId, RunningCommit, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        ActiveRun run = (await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<ActiveRun>();
        publisher.AuditRequests.ShouldHaveSingleItem().Source.ShouldBeNull();
        run.SuppliedSource.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTheSuggestionNoLongerAwaitsTheRequest_FailsTheRunWithoutPreparingIt()
    {
        // Arrange
        FakePublisher publisher = new();

        // Act
        await VettingPipeline(new StubVettingInputQueries(input: null), publisher)
            .StartVettingAsync(VettedSuggestionId, VettingRequestId, RunningCommit, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        FailedRun run = (await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<FailedRun>();
        run.Reason.ShouldBeOfType<FailureReason.ContainerError>();
        publisher.AuditRequests.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheSuggestionDocumentHasNoEvidenceList_FailsTheRunWithoutPreparingIt()
    {
        // Arrange
        FakePublisher publisher = new();

        // Act
        await VettingPipeline(VettingInput(targetRepositoryId: null, suggestionJson: """{"title":"t"}"""), publisher)
            .StartVettingAsync(VettedSuggestionId, VettingRequestId, RunningCommit, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        (await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<FailedRun>();
        publisher.AuditRequests.ShouldBeEmpty();
    }
}
