using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhenDispatched_ThePromptCarriesTheChecksScriptSectionExactlyWhenTheRepositorysPlanOffersNoBranchRules(
        bool branchRulesUnavailableOnPlan)
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        StubRepositoryDispatchQueries dispatchQueries = new(new RepositoryDispatchInfo(
            "owner/repo",
            new Uri("https://github.com/owner/repo.git"),
            "ghp_" + "test_token",
            new WorkerProvider.GitHub(),
            "https://api.github.com/repos/owner/repo/issues",
            "github.com",
            branchRulesUnavailableOnPlan));
        ClaimedRunPipeline sut = BuildHandler(orchestrator: orchestrator, repositoryDispatchQueries: dispatchQueries);

        // Act
        await sut.HandleAsync(BuildEvent(), TestContext.Current.CancellationToken);

        // Assert
        orchestrator.LastSpec.ShouldNotBeNull().SystemPrompt()
            .Contains(SystemPromptBuilder.ChecksScriptSectionMarker, StringComparison.Ordinal)
            .ShouldBe(branchRulesUnavailableOnPlan);
    }
}
