using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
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
    private const string CriteriaVariable = "WORKER_CRITERIA";

    private const string BodyWithCriteria =
        "Retry webhook delivery.\n\n## Acceptance Criteria\n\n- [ ] Retries back off\n- [ ] The log names each attempt\n\n## Notes\n\nNone.";

    [Fact]
    public async Task WhenTheIssueListsCriteria_ThePromptListsThemAndTheContainerGetsTheirCount()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);

        // Act
        await BuildHandler(orchestrator: orchestrator, issueContentQueries: ContentWithBody(BodyWithCriteria))
            .HandleAsync(BuildEvent(), TestContext.Current.CancellationToken);

        // Assert
        WorkerContainerSpec spec = orchestrator.LastSpec.ShouldNotBeNull();
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables[CriteriaVariable].ShouldBe("2"),
            () => spec.SystemPrompt().ShouldContain("<acceptance-criteria>\nAC1: Retries back off\nAC2: The log names each attempt\n</acceptance-criteria>"));
    }

    [Fact]
    public async Task WhenTheIssueListsMoreThanFortyCriteria_OnlyTheFirstFortyAreListedAndCounted()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        string body = "## Acceptance Criteria\n\n" + string.Join('\n', Enumerable.Range(1, 45).Select(number => $"- Criterion {number}"));

        // Act
        await BuildHandler(orchestrator: orchestrator, issueContentQueries: ContentWithBody(body))
            .HandleAsync(BuildEvent(), TestContext.Current.CancellationToken);

        // Assert
        WorkerContainerSpec spec = orchestrator.LastSpec.ShouldNotBeNull();
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables[CriteriaVariable].ShouldBe("40"),
            () => spec.SystemPrompt().ShouldContain("AC40: Criterion 40\n</acceptance-criteria>"),
            () => spec.SystemPrompt().ShouldNotContain("AC41"));
    }

    [Fact]
    public async Task WhenTheIssueListsNoCriteria_TheRunOwesNone()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);

        // Act
        await BuildHandler(orchestrator: orchestrator, issueContentQueries: ContentWithBody("Retry webhook delivery."))
            .HandleAsync(BuildEvent(), TestContext.Current.CancellationToken);

        // Assert
        WorkerContainerSpec spec = orchestrator.LastSpec.ShouldNotBeNull();
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables.ShouldNotContainKey(CriteriaVariable),
            () => spec.SystemPrompt().ShouldNotContain(SystemPromptBuilder.CriterionTestsHeading));
    }

    [Fact]
    public async Task WhenAChecksFixRunsOnAnIssueWithCriteria_ItGetsNoneOfThem()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        DispatchContext checksFix = new DispatchContext.Revision(
            "feat/42-test-issue",
            "https://github.com/owner/repo/pull/7",
            new RevisionTrigger.FailedChecks([new FailingCheck("build", "failure", null)]));

        // Act
        await BuildHandler(orchestrator: orchestrator, issueContentQueries: ContentWithBody(BodyWithCriteria))
            .HandleAsync(BuildEvent(context: checksFix), TestContext.Current.CancellationToken);

        // Assert
        WorkerContainerSpec spec = orchestrator.LastSpec.ShouldNotBeNull();
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables.ShouldNotContainKey(CriteriaVariable),
            () => spec.SystemPrompt().ShouldNotContain(SystemPromptBuilder.CriterionTestsHeading));
    }

    [Fact]
    public async Task WhenARestrictedRunsIssueListsCriteria_ItGetsNoneOfThem()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildHandler(
            orchestrator: orchestrator,
            roleCatalog: new StubWorkerRoleCatalogStore(CatalogWithRestricted(WorkerRole.Triage)),
            issueContentQueries: ContentWithBody(BodyWithCriteria));

        // Act
        await sut.HandleAsync(
            BuildEvent(context: new DispatchContext.Triage(), withoutBranch: true),
            TestContext.Current.CancellationToken);

        // Assert
        WorkerContainerSpec spec = orchestrator.LastSpec.ShouldNotBeNull();
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables.ShouldNotContainKey(CriteriaVariable),
            () => spec.SystemPrompt().ShouldNotContain(SystemPromptBuilder.CriterionTestsHeading));
    }

    private static StubIssueContentQueries ContentWithBody(string body) =>
        new(Result<IssueContent>.Ok(new IssueContent("Add retry", body, [], SpecHashFixtures.Any)));
}
