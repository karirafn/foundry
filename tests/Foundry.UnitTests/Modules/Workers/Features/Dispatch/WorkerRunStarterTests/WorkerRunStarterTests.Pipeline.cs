using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Docker;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;

using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    private const string SuppliedPipelineUrl = "https://github.com/owner/repo/pull/7/checks";

    private static StubPipelineResultQueries PassedPipeline(string commit) =>
        new(Result<PipelineResults>.Ok(new PipelineResults(
            SuppliedPipelineUrl,
            commit,
            [
                new PipelineJobResult("build", "success", "https://github.com/owner/repo/actions/runs/1/job/11", new PipelineJobLogResult.Excerpt("Build succeeded.")),
                new PipelineJobResult("test", "success", "https://github.com/owner/repo/actions/runs/1/job/12", new PipelineJobLogResult.Excerpt("Passed: 812")),
            ])));

    private ClaimedRunPipeline BuildPipelineReviewHandler(StubWorkerOrchestrator orchestrator, StubPipelineResultQueries pipeline) =>
        BuildHandler(
            orchestrator: orchestrator,
            publisher: new FakePublisher(reviewPacket: ReviewPacket),
            roleCatalog: new StubWorkerRoleCatalogStore(CatalogWithRestricted(WorkerRole.Review)),
            issueContentQueries: ReviewContentQueries(),
            pipelineResultQueries: pipeline);

    [Fact]
    public async Task WhenAReviewFollowsPassedChecks_ItsFactsHoldThePipelineUrlAndEveryJobStatus()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true, containerId: "container-review");
        StubPipelineResultQueries pipeline = PassedPipeline(ReviewedCommitSha);
        ClaimedRunPipeline sut = BuildPipelineReviewHandler(orchestrator, pipeline);

        // Act
        await sut.HandleAsync(
            BuildReviewEvent(ReviewContext() with { ChecksPassed = true }),
            TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        ActiveRun run = (await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<ActiveRun>();
        PipelineFacts.Read read = run.SuppliedReviewFacts.ShouldNotBeNull().Pipeline.ShouldBeOfType<PipelineFacts.Read>();
        WorkerContainerSpec spec = orchestrator.LastSpec.ShouldNotBeNull();
        read.ShouldSatisfyAllConditions(
            () => pipeline.Requests.ShouldHaveSingleItem().HeadCommit.ShouldBe(ReviewedCommitSha),
            () => read.Url.ShouldBe(SuppliedPipelineUrl),
            () => read.Jobs.Select(job => (job.Name, job.Status)).ShouldBe([("build", "success"), ("test", "success")]),
            () => spec.EnvironmentVariables["SYSTEM_PROMPT"].ShouldContain("Pipeline: " + SuppliedPipelineUrl),
            () => spec.Files.Select(file => file.Path).ShouldContain("/handoff/in/review/pipeline/pipeline.json"),
            () => spec.Files.Select(file => file.Path).ShouldContain("/handoff/in/review/pipeline/2-test.log"));
    }

    [Fact]
    public async Task WhenAReviewFollowsChecksThatDidNotPass_ItReadsNoPipeline()
    {
        // Arrange
        StubPipelineResultQueries pipeline = PassedPipeline(ReviewedCommitSha);
        ClaimedRunPipeline sut = BuildPipelineReviewHandler(new StubWorkerOrchestrator(succeeds: true, containerId: "container-review"), pipeline);

        // Act
        await sut.HandleAsync(BuildReviewEvent(ReviewContext() with { ChecksPassed = false }), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        WorkerRun run = await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
        run.ShouldSatisfyAllConditions(
            () => pipeline.Requests.ShouldBeEmpty(),
            () => run.SuppliedReviewFacts.ShouldNotBeNull().Pipeline.ShouldBeNull());
    }

    [Fact]
    public async Task WhenAReviewsPipelineCannotBeRead_TheReviewStartsWithThePipelineMarkedUnreadable()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true, containerId: "container-review");
        ClaimedRunPipeline sut = BuildPipelineReviewHandler(orchestrator, new StubPipelineResultQueries());

        // Act
        await sut.HandleAsync(BuildReviewEvent(ReviewContext() with { ChecksPassed = true }), TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        ActiveRun run = (await _dbContext.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<ActiveRun>();
        run.SuppliedReviewFacts.ShouldNotBeNull().Pipeline.ShouldBeOfType<PipelineFacts.Unreadable>()
            .Reason.ShouldBe(StubPipelineResultQueries.NoPipelineMessage);
    }

    [Fact]
    public async Task WhenARevisionStarts_ItsPromptAndInputFilesCarryThePipelineUrl()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true, containerId: "container-revision");
        StubPipelineResultQueries pipeline = PassedPipeline(ReviewedCommitSha);
        ClaimedRunPipeline sut = BuildHandler(orchestrator: orchestrator, pipelineResultQueries: pipeline);
        DispatchContext context = new DispatchContext.Revision("feat/42-test-issue", ReviewedPullRequest, new RevisionTrigger.InputProvided());

        // Act
        await sut.HandleAsync(BuildEvent(context: context), TestContext.Current.CancellationToken);

        // Assert
        WorkerContainerSpec spec = orchestrator.LastSpec.ShouldNotBeNull();
        string manifest = spec.Files.OfType<ContainerFile.Regular>()
            .Single(file => file.Path == "/handoff/in/pipeline/pipeline.json").Content;
        spec.ShouldSatisfyAllConditions(
            () => pipeline.Requests.ShouldHaveSingleItem().HeadCommit.ShouldBeNull(),
            () => spec.EnvironmentVariables["SYSTEM_PROMPT"].ShouldContain("## CI pipeline\n\nPipeline: " + SuppliedPipelineUrl),
            () => manifest.ShouldContain(SuppliedPipelineUrl));
    }

    [Fact]
    public async Task WhenARevisionFollowsFailedChecks_ItReadsNoPipeline()
    {
        // Arrange
        StubPipelineResultQueries pipeline = PassedPipeline(ReviewedCommitSha);
        ClaimedRunPipeline sut = BuildHandler(pipelineResultQueries: pipeline);
        DispatchContext context = new DispatchContext.Revision(
            "feat/42-test-issue",
            ReviewedPullRequest,
            new RevisionTrigger.FailedChecks([new FailingCheck("test", "failure", null, false)]));

        // Act
        await sut.HandleAsync(BuildEvent(context: context), TestContext.Current.CancellationToken);

        // Assert
        pipeline.Requests.ShouldBeEmpty();
    }
}
