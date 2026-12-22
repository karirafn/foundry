using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    private const string CheckedHead = "abcdefabcdefabcdefabcdefabcdefabcdefabcd";

    private static readonly FailingCheck ChecksScriptFailure = new(ChecksScript.Path, "failure", null);

    private async Task FinishChecksRunAsync(MonitoredRepositoryId repositoryId, string logTail)
    {
        DateTimeOffset startedAt = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
        ChecksRun run = ChecksRun.Request(
            repositoryId,
            42,
            BranchName.From("feat/42-fix"),
            CommitSha.From(CheckedHead),
            startedAt);
        run.Start(RunSourceTokenHash.Of("checks-token"), startedAt);
        run.End(new ChecksRunResult.Failed(1), logTail, startedAt.AddMinutes(2));
        _dbContext.Set<ChecksRun>().Add(run);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
    }

    private static DispatchContext.Revision ChecksScriptRevision(string? headSha) =>
        new(
            "feat/42-fix",
            "https://github.com/owner/repo/pull/10",
            new RevisionTrigger.FailedChecks([ChecksScriptFailure], headSha));

    [Fact]
    public async Task WhenFoundryRanTheFailedChecks_RendersTheStoredLogTailAndReadsNoProviderLogs()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        await FinishChecksRunAsync(repositoryId, "not ok 41 deploy skips an unchanged config");
        StubWorkerOrchestrator orchestrator = new(succeeds: true, containerId: "c-checks-run-log");
        StubFailingJobLogQueries logQueries = new();
        ClaimedRunPipeline sut = BuildHandler(orchestrator: orchestrator, failingJobLogQueries: logQueries);
        IssueClaimed @event = BuildEvent(
            branchName: "feat/42-fix",
            monitoredRepositoryId: repositoryId,
            context: ChecksScriptRevision(CheckedHead));

        // Act
        await sut.HandleAsync(@event, TestContext.Current.CancellationToken);

        // Assert
        string prompt = orchestrator.LastSpec.ShouldNotBeNull().SystemPrompt();
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain(
                "<failing-job-log name=\".foundry/checks.sh\">\nnot ok 41 deploy skips an unchanged config\n</failing-job-log>"),
            () => logQueries.RequestedChecks.ShouldBeEmpty(),
            () => prompt.ShouldNotContain("No JUnit test report"));
    }

    [Fact]
    public async Task WhenFoundryHasNoRunOfTheFailedHead_ListsTheChecksScriptWithoutALog()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true, containerId: "c-checks-run-missing");
        StubFailingJobLogQueries logQueries = new();
        ClaimedRunPipeline sut = BuildHandler(orchestrator: orchestrator, failingJobLogQueries: logQueries);
        IssueClaimed @event = BuildEvent(branchName: "feat/42-fix", context: ChecksScriptRevision(CheckedHead));

        // Act
        await sut.HandleAsync(@event, TestContext.Current.CancellationToken);

        // Assert
        string prompt = orchestrator.LastSpec.ShouldNotBeNull().SystemPrompt();
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("- .foundry/checks.sh (failure)"),
            () => prompt.ShouldNotContain("<failing-job-log"),
            () => logQueries.RequestedChecks.ShouldBeEmpty());
    }
}
