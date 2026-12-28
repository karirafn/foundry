using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Shared;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    private const string OwesScreenshotsVariable = "WORKER_OWES_SCREENSHOTS";
    private const string TimeoutMinutesVariable = "WORKER_TIMEOUT_MINUTES";

    [Fact]
    public async Task WhenTheRunOwesScreenshots_TheContainerIsToldSo()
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
        orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables[OwesScreenshotsVariable].ShouldBe("1");
    }

    [Fact]
    public async Task WhenTriageRequiredScreenshotsForAChecksFix_TheContainerIsNotToldItOwesThem()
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
        orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables.ShouldNotContainKey(OwesScreenshotsVariable);
    }

    [Fact]
    public async Task WhenTriageRequiredScreenshotsOnAnImageWithoutABrowser_TheContainerIsNotToldItOwesThem()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);

        // Act
        await BuildHandler(orchestrator: orchestrator)
            .HandleAsync(BuildEvent(screenshots: ScreenshotRequirement.Required), TestContext.Current.CancellationToken);

        // Assert
        orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables.ShouldNotContainKey(OwesScreenshotsVariable);
    }

    [Fact]
    public async Task WhenARunWithABranchStarts_TheContainerGetsTheRunTimeout()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildHandler(
            orchestrator: orchestrator,
            settingsQueries: new StubGlobalSettingsQueries(timeoutMinutes: 75));

        // Act
        await sut.HandleAsync(BuildEvent(), TestContext.Current.CancellationToken);

        // Assert
        orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables[TimeoutMinutesVariable].ShouldBe("75");
    }

    [Fact]
    public async Task WhenARunWithoutABranchStarts_TheContainerGetsNoRunTimeoutOrScreenshotDebt()
    {
        // Arrange
        await StoreToolchainAsync(ToolchainImageId, ToolchainFixtures.With(chromium: true, playwrightCore: true));
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildHandler(
            orchestrator: orchestrator,
            roleCatalog: new StubWorkerRoleCatalogStore(CatalogWithRestricted(WorkerRole.Triage)));

        // Act
        await sut.HandleAsync(
            BuildEvent(context: new DispatchContext.Triage(), withoutBranch: true, screenshots: ScreenshotRequirement.Required),
            TestContext.Current.CancellationToken);

        // Assert
        IReadOnlyDictionary<string, string> environment = orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables;
        environment.ShouldNotContainKey(TimeoutMinutesVariable);
        environment.ShouldNotContainKey(OwesScreenshotsVariable);
    }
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
        orchestrator.LastSpec.ShouldNotBeNull().SystemPrompt()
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
        orchestrator.LastSpec.ShouldNotBeNull().SystemPrompt()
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
        orchestrator.LastSpec.ShouldNotBeNull().SystemPrompt()
            .ShouldNotContain(SystemPromptBuilder.PullRequestScreenshotsSectionMarker);
        (await DispatchedRunAsync()).ScreenshotRequirement.ShouldBe(ScreenshotRequirement.None);
    }
}
