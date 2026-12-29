using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    private const string DescriptionItemsVariable = "WORKER_DESCRIPTION_ITEMS";

    [Fact]
    public async Task WhenTheClaimListsDescriptionItems_ThePromptListsThemAndTheContainerGetsTheirCount()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);

        // Act
        await BuildHandler(orchestrator: orchestrator).HandleAsync(
            BuildEvent(descriptionItems: ["The commands run and their outcome", "The post-merge steps"]),
            TestContext.Current.CancellationToken);

        // Assert
        WorkerContainerSpec spec = orchestrator.LastSpec.ShouldNotBeNull();
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables[DescriptionItemsVariable].ShouldBe("2"),
            () => spec.SystemPrompt().ShouldContain("D1: The commands run and their outcome\nD2: The post-merge steps\n"));
    }

    [Fact]
    public async Task WhenTheClaimListsDescriptionItems_TheRunStoresTheirTexts()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);

        // Act
        await BuildHandler(orchestrator: orchestrator).HandleAsync(
            BuildEvent(descriptionItems: ["The commands run and their outcome", "The post-merge steps"]),
            TestContext.Current.CancellationToken);

        // Assert
        (await DispatchedRunAsync()).DescriptionItems.ShouldBe(["The commands run and their outcome", "The post-merge steps"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenTheClaimListsNoDescriptionItems_TheRunOwesNone(bool emptyList)
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);

        // Act
        await BuildHandler(orchestrator: orchestrator).HandleAsync(
            BuildEvent(descriptionItems: emptyList ? [] : null),
            TestContext.Current.CancellationToken);

        // Assert
        WorkerContainerSpec spec = orchestrator.LastSpec.ShouldNotBeNull();
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables.ShouldNotContainKey(DescriptionItemsVariable),
            () => spec.SystemPrompt().ShouldNotContain(SystemPromptBuilder.DescriptionItemsHeading));
        (await DispatchedRunAsync()).DescriptionItems.ShouldBeNull();
    }

    [Fact]
    public async Task WhenARestrictedRunsClaimListsDescriptionItems_ItGetsNoneOfThem()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildHandler(
            orchestrator: orchestrator,
            roleCatalog: new StubWorkerRoleCatalogStore(CatalogWithRestricted(WorkerRole.Triage)));

        // Act
        await sut.HandleAsync(
            BuildEvent(context: new DispatchContext.Triage(), withoutBranch: true, descriptionItems: ["The post-merge steps"]),
            TestContext.Current.CancellationToken);

        // Assert
        WorkerContainerSpec spec = orchestrator.LastSpec.ShouldNotBeNull();
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables.ShouldNotContainKey(DescriptionItemsVariable),
            () => spec.SystemPrompt().ShouldNotContain(SystemPromptBuilder.DescriptionItemsHeading));
        (await DispatchedRunAsync()).DescriptionItems.ShouldBeNull();
    }
}
