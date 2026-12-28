using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Docker;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Improvement;
using Foundry.UnitTests.Fakes.Workers;

using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    private const string RunningCommit = "0123456789abcdef0123456789abcdef01234567";
    private const string RetrospectiveSystemPrompt = "You audit Foundry from the packet.";

    private static readonly Guid RetrospectiveAuditId = Guid.Parse("7c2d4a0e-1b3f-4e55-8a6b-9c0d1e2f3a4b");
    private static readonly Guid FoundryRepositoryId = Guid.Parse("1f2e3d4c-5b6a-4978-8a9b-0c1d2e3f4a5b");

    private static StubWorkerRoleCatalogStore RetrospectiveCatalog()
    {
        WorkerRoleCatalog implementOnly = StubWorkerRoleCatalogStore.Catalog();
        WorkerRoleDefinition retrospective = new(
            WorkerRole.Retrospective,
            WorkerCapability.Restricted,
            new RolePlugin(WorkerRole.Retrospective.Name, "Audits Foundry.", [], []),
            RetrospectiveSystemPrompt,
            "Audit Foundry.",
            VerdictSchema: null);

        return new StubWorkerRoleCatalogStore(implementOnly with
        {
            Content = implementOnly.Content! with { Roles = [.. implementOnly.Content!.Roles, retrospective] },
        });
    }

    private static StubRetrospectiveInputQueries Input(RetrospectiveSource source, string? frictionJson = null) =>
        new(new RetrospectiveInput(
            RetrospectiveAuditId,
            """{"entries": []}""",
            """{"open": []}""",
            """[]""",
            TrackRecordJson: null,
            frictionJson,
            source));

    private ClaimedRunPipeline RetrospectivePipeline(
        StubRetrospectiveInputQueries input,
        FakePublisher publisher,
        StubWorkerOrchestrator? orchestrator = null,
        StubRepositoryDispatchQueries? repositoryDispatchQueries = null) =>
        BuildHandler(
            orchestrator: orchestrator,
            publisher: publisher,
            roleCatalog: RetrospectiveCatalog(),
            repositoryDispatchQueries: repositoryDispatchQueries,
            retrospectiveInputQueries: input);

    [Fact]
    public async Task WhenARetrospectiveStartsWithTheSourceAvailable_RunsARestrictedContainerOnTheBundledCommit()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true, containerId: "retrospective-1");
        FakePublisher publisher = new()
        {
            AuditOutcome = new AuditPrepareOutcome.Prepared(
                new RetrospectiveSourceFacts(RunningCommit, ["src/A.cs"]),
                CommitNotOnRemote: false,
                Target: null),
        };

        // Act
        await RetrospectivePipeline(Input(new RetrospectiveSource.Repository(FoundryRepositoryId)), publisher, orchestrator)
            .StartRetrospectiveAsync(RetrospectiveAuditId, RunningCommit, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        ActiveRun run = (await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<ActiveRun>();
        AuditPrepareRequest request = publisher.AuditRequests.ShouldHaveSingleItem();
        IReadOnlyDictionary<string, string> env = orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables;
        RetrospectiveRunStarted started = _integrationEvents.DispatchedEvents.OfType<RetrospectiveRunStarted>().ShouldHaveSingleItem();
        run.ShouldSatisfyAllConditions(
            () => run.IssueId.ShouldBeNull(),
            () => run.SuppliedSource.ShouldNotBeNull().Commit.ShouldBe(RunningCommit),
            () => request.Source.ShouldNotBeNull().Commit.Value.ShouldBe(RunningCommit),
            () => request.Input.ShouldBeOfType<AuditInputFiles.Retrospective>().PacketJson.ShouldBe("""{"entries": []}"""),
            () => env["WORKER_ROLE"].ShouldBe("retrospective"),
            () => env["WORKER_CODE_INTELLIGENCE"].ShouldBe("false"),
            () => env["RUN_SUBJECT"].ShouldBe("none"),
            () => env["SOURCE_COMMIT"].ShouldBe(RunningCommit),
            () => env.ShouldNotContainKey("ISSUE_NUMBER"),
            () => env.ShouldNotContainKey("GIT_PAT"),
            () => started.AuditId.ShouldBe(RetrospectiveAuditId),
            () => started.Commit.ShouldBe(RunningCommit),
            () => started.SourceUnavailableReason.ShouldBeNull());
    }

    [Fact]
    public async Task WhenTheAuditHasFrictionNotes_HandsThemToThePublisher()
    {
        // Arrange
        FakePublisher publisher = new()
        {
            AuditOutcome = new AuditPrepareOutcome.Prepared(
                new RetrospectiveSourceFacts(RunningCommit, ["src/A.cs"]),
                CommitNotOnRemote: false,
                Target: null),
        };

        // Act
        await RetrospectivePipeline(
                Input(new RetrospectiveSource.Repository(FoundryRepositoryId), frictionJson: """{"groups": []}"""),
                publisher,
                new StubWorkerOrchestrator(succeeds: true, containerId: "retrospective-1"))
            .StartRetrospectiveAsync(RetrospectiveAuditId, RunningCommit, TestContext.Current.CancellationToken);

        // Assert
        publisher.AuditRequests.ShouldHaveSingleItem().Input.ShouldBeOfType<AuditInputFiles.Retrospective>().FrictionJson.ShouldBe("""{"groups": []}""");
    }

    [Fact]
    public async Task WhenARetrospectiveStarts_ItsSystemPromptLeadsWithTheRestrictedSafetyRules()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true, containerId: "retrospective-1");

        // Act
        await RetrospectivePipeline(Input(new RetrospectiveSource.Unavailable(SourceUnavailableReasons.RepositoryUnset)), new FakePublisher(), orchestrator)
            .StartRetrospectiveAsync(RetrospectiveAuditId, RunningCommit, TestContext.Current.CancellationToken);

        // Assert
        string systemPrompt = orchestrator.LastSpec.ShouldNotBeNull().SystemPrompt();
        systemPrompt.ShouldStartWith("IMPORTANT SAFETY RULES");
        systemPrompt.ShouldEndWith(RetrospectiveSystemPrompt);
    }

    [Fact]
    public async Task WhenARetrospectiveStarts_ItsSystemPromptTravelsAsAFileAndNotInTheEnvironment()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true, containerId: "retrospective-1");

        // Act
        await RetrospectivePipeline(Input(new RetrospectiveSource.Unavailable(SourceUnavailableReasons.RepositoryUnset)), new FakePublisher(), orchestrator)
            .StartRetrospectiveAsync(RetrospectiveAuditId, RunningCommit, TestContext.Current.CancellationToken);

        // Assert
        WorkerContainerSpec spec = orchestrator.LastSpec.ShouldNotBeNull();
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables.ShouldNotContainKey("SYSTEM_PROMPT"),
            () => spec.Files.ShouldBe(
            [
                new ContainerFile.Directory("/handoff/in", 1000, 1000, 0b111_101_101),
                new ContainerFile.Regular(
                    "/handoff/in/system-prompt.md",
                    SystemPromptBuilder.BuildWithoutIssue(RetrospectiveSystemPrompt),
                    1000,
                    1000,
                    0b110_100_100),
            ]));
    }

    [Fact]
    public async Task WhenTheFoundryRepositoryIsUnset_StartsOnThePacketOnlyAndRecordsWhy()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true, containerId: "retrospective-1");
        FakePublisher publisher = new();

        // Act
        await RetrospectivePipeline(Input(new RetrospectiveSource.Unavailable(SourceUnavailableReasons.RepositoryUnset)), publisher, orchestrator)
            .StartRetrospectiveAsync(RetrospectiveAuditId, RunningCommit, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        RetrospectiveRunStarted started = _integrationEvents.DispatchedEvents.OfType<RetrospectiveRunStarted>().ShouldHaveSingleItem();
        started.ShouldSatisfyAllConditions(
            () => started.Commit.ShouldBeNull(),
            () => started.SourceUnavailableReason.ShouldBe("repository_unset"),
            () => publisher.AuditRequests.ShouldHaveSingleItem().Source.ShouldBeNull(),
            () => orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables.ShouldNotContainKey("SOURCE_COMMIT"));
    }

    [Fact]
    public async Task WhenTheRunningBuildCarriesNoCommit_StartsOnThePacketOnlyAndRecordsWhy()
    {
        // Arrange
        FakePublisher publisher = new();

        // Act
        await RetrospectivePipeline(Input(new RetrospectiveSource.Repository(FoundryRepositoryId)), publisher)
            .StartRetrospectiveAsync(RetrospectiveAuditId, foundryCommit: null, TestContext.Current.CancellationToken);

        // Assert
        _integrationEvents.DispatchedEvents.OfType<RetrospectiveRunStarted>().ShouldHaveSingleItem()
            .SourceUnavailableReason.ShouldBe("no_running_commit");
        publisher.AuditRequests.ShouldHaveSingleItem().Source.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTheCommitIsNotOnTheRemote_StartsOnThePacketOnlyAndRecordsWhy()
    {
        // Arrange
        FakePublisher publisher = new()
        {
            AuditOutcome = new AuditPrepareOutcome.Prepared(Source: null, CommitNotOnRemote: true, Target: null),
        };

        // Act
        await RetrospectivePipeline(Input(new RetrospectiveSource.Repository(FoundryRepositoryId)), publisher)
            .StartRetrospectiveAsync(RetrospectiveAuditId, RunningCommit, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        RetrospectiveRunStarted started = _integrationEvents.DispatchedEvents.OfType<RetrospectiveRunStarted>().ShouldHaveSingleItem();
        ActiveRun run = (await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<ActiveRun>();
        started.ShouldSatisfyAllConditions(
            () => started.Commit.ShouldBeNull(),
            () => started.SourceUnavailableReason.ShouldBe("commit_not_on_remote"),
            () => run.SuppliedSource.ShouldBeNull());
    }

    [Fact]
    public async Task WhenTheFoundryRepositoryHasBeenRemoved_StartsOnThePacketOnlyAndRecordsWhy()
    {
        // Arrange
        FakePublisher publisher = new();

        // Act
        await RetrospectivePipeline(
                Input(new RetrospectiveSource.Repository(FoundryRepositoryId)),
                publisher,
                repositoryDispatchQueries: new StubRepositoryDispatchQueries(info: null))
            .StartRetrospectiveAsync(RetrospectiveAuditId, RunningCommit, TestContext.Current.CancellationToken);

        // Assert
        _integrationEvents.DispatchedEvents.OfType<RetrospectiveRunStarted>().ShouldHaveSingleItem()
            .SourceUnavailableReason.ShouldBe("repository_removed");
    }

    [Fact]
    public async Task WhenTheFoundryRepositorysAccountHasNoGitPat_FailsTheRunAsEmptyGitPat()
    {
        // Arrange
        FakePublisher publisher = new();

        // Act
        await RetrospectivePipeline(
                Input(new RetrospectiveSource.Repository(FoundryRepositoryId)),
                publisher,
                repositoryDispatchQueries: StubRepositoryDispatchQueries.WithToken(null))
            .StartRetrospectiveAsync(RetrospectiveAuditId, RunningCommit, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        FailedRun run = (await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<FailedRun>();
        run.ShouldSatisfyAllConditions(
            () => run.Reason.ShouldBeOfType<FailureReason.ContainerError>().Summary.ShouldContain("No Git PAT"),
            () => publisher.AuditRequests.ShouldBeEmpty(),
            () => _integrationEvents.DispatchedEvents.OfType<RetrospectiveRunStarted>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenTheAuditIsNoLongerOpen_FailsTheRunWithoutPreparingIt()
    {
        // Arrange
        FakePublisher publisher = new();

        // Act
        await RetrospectivePipeline(new StubRetrospectiveInputQueries(input: null), publisher)
            .StartRetrospectiveAsync(RetrospectiveAuditId, RunningCommit, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        (await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<FailedRun>();
        publisher.AuditRequests.ShouldBeEmpty();
    }
}
