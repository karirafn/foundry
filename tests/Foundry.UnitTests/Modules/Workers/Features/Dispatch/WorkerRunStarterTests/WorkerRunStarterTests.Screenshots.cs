using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Shared;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    [Fact]
    public async Task WhenTriageRequiredScreenshotsOnABrowserImage_ThePromptAsksForThemAndTheRunOwesThem()
    {
        // Arrange
        await StoreToolchainAsync(ToolchainImageId, ToolchainFixtures.With(chromium: true, playwrightCore: true));
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildHandler(
            orchestrator: orchestrator,
            roleCatalog: StubWorkerRoleCatalogStore.With(imageId: ToolchainImageId));

        // Act
        await sut.HandleAsync(BuildEvent(screenshots: ScreenshotRequirement.Required), TestContext.Current.CancellationToken);

        // Assert
        orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables["SYSTEM_PROMPT"]
            .ShouldContain(SystemPromptBuilder.PullRequestScreenshotsSectionMarker);
        (await DispatchedRunAsync()).ScreenshotRequirement.ShouldBe(ScreenshotRequirement.Required);
    }

    [Fact]
    public async Task WhenTriageRequiredScreenshotsForAChecksFix_ThePromptOmitsThemAndTheRunOwesNone()
    {
        // Arrange
        await StoreToolchainAsync(ToolchainImageId, ToolchainFixtures.With(chromium: true, playwrightCore: true));
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildHandler(
            orchestrator: orchestrator,
            roleCatalog: StubWorkerRoleCatalogStore.With(imageId: ToolchainImageId));
        DispatchContext checksFix = new DispatchContext.Revision(
            "feat/42-test-issue",
            "https://github.com/owner/repo/pull/7",
            new RevisionTrigger.FailedChecks([new FailingCheck("build", "failure", null)]));

        // Act
        await sut.HandleAsync(
            BuildEvent(context: checksFix, screenshots: ScreenshotRequirement.Required),
            TestContext.Current.CancellationToken);

        // Assert
        orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables["SYSTEM_PROMPT"]
            .ShouldNotContain(SystemPromptBuilder.PullRequestScreenshotsSectionMarker);
        (await DispatchedRunAsync()).ScreenshotRequirement.ShouldBe(ScreenshotRequirement.None);
    }

    [Fact]
    public async Task WhenTheClaimCarriesNoScreenshotRequirement_TheRunOwesNone()
    {
        // Arrange
        await StoreToolchainAsync(ToolchainImageId, ToolchainFixtures.With(chromium: true, playwrightCore: true));
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildHandler(
            orchestrator: orchestrator,
            roleCatalog: StubWorkerRoleCatalogStore.With(imageId: ToolchainImageId));

        // Act
        await sut.HandleAsync(BuildEvent(), TestContext.Current.CancellationToken);

        // Assert
        orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables["SYSTEM_PROMPT"]
            .ShouldNotContain(SystemPromptBuilder.PullRequestScreenshotsSectionMarker);
        (await DispatchedRunAsync()).ScreenshotRequirement.ShouldBe(ScreenshotRequirement.None);
    }
}
