using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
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
    private static StubWorkerRoleCatalogStore PostmortemCatalog()
    {
        WorkerRoleCatalog implementOnly = StubWorkerRoleCatalogStore.Catalog();
        WorkerRoleDefinition postmortem = new(
            WorkerRole.Postmortem,
            WorkerCapability.Restricted,
            new RolePlugin(WorkerRole.Postmortem.Name, "Diagnoses a finished issue.", [], []),
            "You are diagnosing finished issue #{issueNumber}.\n\n{issueContent}",
            "Diagnose issue #{issueNumber}.",
            VerdictSchema: null);

        return new StubWorkerRoleCatalogStore(implementOnly with
        {
            Content = implementOnly.Content! with { Roles = [.. implementOnly.Content!.Roles, postmortem] },
        });
    }

    private static FinishedIssueDispatch FinishedIssue(MonitoredRepositoryId? repositoryId = null) =>
        new(
            IssueId.New(),
            7,
            "Finished issue",
            "owner/repo",
            new Uri("https://github.com/owner/repo.git"),
            repositoryId ?? MonitoredRepositoryId.New(),
            new WorkerProvider.GitHub(),
            "https://api.github.com/repos/owner/repo/issues/7",
            [new IssueTransitionFact("completed", null, 2, null, null, DateTimeOffset.UnixEpoch)],
            [],
            false);

    [Fact]
    public async Task WhenAPostmortemStarts_RunsARestrictedContainerOnTheDefaultBranchWithThePostmortemInput()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true, containerId: "postmortem-1");
        FakePublisher publisher = new();
        FinishedIssueDispatch finished = FinishedIssue();

        // Act
        await BuildHandler(orchestrator: orchestrator, publisher: publisher, roleCatalog: PostmortemCatalog())
            .StartPostmortemAsync(finished, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        WorkerRun run = await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
        IReadOnlyDictionary<string, string> env = orchestrator.LastSpec.ShouldNotBeNull().EnvironmentVariables;
        run.ShouldSatisfyAllConditions(
            () => run.ShouldBeOfType<ActiveRun>(),
            () => run.IssueId.ShouldBe(finished.IssueId),
            () => run.Role.ShouldBe(WorkerRole.Postmortem),
            () => publisher.Requests.ShouldHaveSingleItem().RunBranch.ShouldBeNull(),
            () => env["WORKER_ROLE"].ShouldBe("postmortem"),
            () => env["WORKER_CODE_INTELLIGENCE"].ShouldBe("false"),
            () => orchestrator.LastSpec.ShouldNotBeNull().SystemPrompt().ShouldContain("<postmortem-input issue=\"7\">"),
            () => env.ShouldNotContainKey("BRANCH_NAME"));
    }

    [Fact]
    public async Task WhenAPostmortemStarts_SuppliesTheSuggestionsForItsRepositoryAndRecordsTheirShortIds()
    {
        // Arrange
        FinishedIssueDispatch finished = FinishedIssue();
        Guid suggestionId = Guid.NewGuid();
        StubPostmortemSuggestionQueries suggestions = new(
            new PostmortemSuggestionEntry.Closed(suggestionId, "dismissed", "Install the linter", "Not worth it"));
        StubWorkerOrchestrator orchestrator = new(succeeds: true, containerId: "postmortem-1");

        // Act
        await BuildHandler(orchestrator: orchestrator, roleCatalog: PostmortemCatalog(), postmortemSuggestionQueries: suggestions)
            .StartPostmortemAsync(finished, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        WorkerRun run = await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
        run.ShouldSatisfyAllConditions(
            () => suggestions.RequestedRepositoryIds.ShouldBe([finished.MonitoredRepositoryId.Value]),
            () => run.SuppliedPostmortemSuggestions.ShouldBe([new PostmortemSuggestionRef("s1", suggestionId)]),
            () => orchestrator.LastSpec.ShouldNotBeNull().SystemPrompt()
                .ShouldContain("<suggestion id=\"s1\" state=\"dismissed\">"));
    }

    [Fact]
    public async Task WhenAPostmortemsPrepareFindsTheProviderUnreachable_PausesTheRepositorysHost()
    {
        // Arrange
        await SeedDispatchPauseAsync();
        CapturingSystemNotificationBroadcaster broadcaster = new();
        StubRepositoryDispatchQueries dispatchQueries = new(new RepositoryDispatchInfo(
            "owner/repo",
            new Uri("https://gitlab.example.test/owner/repo.git"),
            "glpat_test_token",
            new WorkerProvider.GitLab(),
            "https://gitlab.example.test/api/v4/projects/owner%2Frepo/issues",
            "gitlab.example.test"));
        FailureReason reason = new FailureReason.ProviderUnreachable("fatal: unable to access: Could not resolve host");

        // Act
        await BuildHandler(
                repositoryDispatchQueries: dispatchQueries,
                publisher: new FakePublisher(new PrepareOutcome.Failed(reason)),
                broadcaster: broadcaster,
                roleCatalog: PostmortemCatalog())
            .StartPostmortemAsync(FinishedIssue(), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        WorkerRun run = await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
        DispatchPause settings = await _dbContext.Set<DispatchPause>().SingleAsync(TestContext.Current.CancellationToken);
        run.ShouldBeOfType<FailedRun>().Reason.ShouldBe(reason);
        settings.HostPauses.ShouldHaveSingleItem().Host.ShouldBe("gitlab.example.test");
        broadcaster.SentNotifications.ShouldHaveSingleItem().Category.ShouldBe("dispatch");
    }

    [Fact]
    public async Task WhenAPostmortemsPrepareIsRejected_TellsMonitoringTheRunsTokenWasRejected()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        FailureReason reason = new FailureReason.TokenRejected(
            "could not reach the repository: fatal: unable to access 'x': The requested URL returned error: 401");

        // Act
        await BuildHandler(publisher: new FakePublisher(new PrepareOutcome.Failed(reason)), roleCatalog: PostmortemCatalog())
            .StartPostmortemAsync(FinishedIssue(repositoryId), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        WorkerRun run = await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
        _integrationEvents.DispatchedEvents.OfType<WorkerRunTokenRejected>().ShouldHaveSingleItem()
            .ShouldBe(new WorkerRunTokenRejected(run.Id, repositoryId.Value));
    }

    [Fact]
    public async Task WhenAPostmortemStartsItsContainer_PublishesThatItsRunStarted()
    {
        // Arrange
        FinishedIssueDispatch finished = FinishedIssue();

        // Act
        await BuildHandler(roleCatalog: PostmortemCatalog())
            .StartPostmortemAsync(finished, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        WorkerRun run = await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
        PostmortemRunStarted started = _integrationEvents.DispatchedEvents.OfType<PostmortemRunStarted>().ShouldHaveSingleItem();
        (started.IssueId, started.WorkerRunId).ShouldBe((finished.IssueId.Value, run.Id));
    }

    [Fact]
    public async Task WhenAPostmortemsContainerFailsToStart_PublishesNoStart()
    {
        // Act
        await BuildHandler(
                orchestrator: new StubWorkerOrchestrator(succeeds: false, errorMessage: "Docker daemon unreachable"),
                roleCatalog: PostmortemCatalog())
            .StartPostmortemAsync(FinishedIssue(), TestContext.Current.CancellationToken);

        // Assert
        _integrationEvents.DispatchedEvents.OfType<PostmortemRunStarted>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenAnImplementRunStartsItsContainer_PublishesNoPostmortemStart()
    {
        // Act
        await BuildHandler().HandleAsync(BuildEvent(), TestContext.Current.CancellationToken);

        // Assert
        _integrationEvents.DispatchedEvents.OfType<PostmortemRunStarted>().ShouldBeEmpty();
    }
}
