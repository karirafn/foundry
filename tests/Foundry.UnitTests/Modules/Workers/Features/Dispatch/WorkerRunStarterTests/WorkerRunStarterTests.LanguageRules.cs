using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    private const string LanguageRulesVariable = "WORKER_LANGUAGE_RULES";

    [Fact]
    public async Task WhenAnImplementRunStarts_TheContainerTurnsLanguageRulesOn()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);

        // Act
        await BuildHandler(orchestrator: orchestrator).HandleAsync(BuildEvent(), TestContext.Current.CancellationToken);

        // Assert
        orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables[LanguageRulesVariable].ShouldBe("on");
    }

    [Fact]
    public async Task WhenAReviewRunStarts_TheContainerTurnsLanguageRulesOn()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);

        // Act
        await BuildReviewHandler(orchestrator: orchestrator)
            .HandleAsync(BuildEvent(context: ReviewContext(), withoutBranch: true), TestContext.Current.CancellationToken);

        // Assert
        orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables[LanguageRulesVariable].ShouldBe("on");
    }

    [Fact]
    public async Task WhenATriageRunStarts_TheContainerCarriesNoLanguageRulesSwitch()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildHandler(
            orchestrator: orchestrator,
            roleCatalog: new StubWorkerRoleCatalogStore(CatalogWithRestricted(WorkerRole.Triage)));

        // Act
        await sut.HandleAsync(
            BuildEvent(context: new DispatchContext.Triage(), withoutBranch: true),
            TestContext.Current.CancellationToken);

        // Assert
        orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables.ShouldNotContainKey(LanguageRulesVariable);
    }

    [Fact]
    public async Task WhenAPostmortemStarts_TheContainerCarriesNoLanguageRulesSwitch()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);

        // Act
        await BuildHandler(orchestrator: orchestrator, roleCatalog: PostmortemCatalog())
            .StartPostmortemAsync(FinishedIssue(), TestContext.Current.CancellationToken);

        // Assert
        orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables.ShouldNotContainKey(LanguageRulesVariable);
    }

    [Fact]
    public async Task WhenARetrospectiveStarts_TheContainerCarriesNoLanguageRulesSwitch()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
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

        // Assert
        orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables.ShouldNotContainKey(LanguageRulesVariable);
    }
}
