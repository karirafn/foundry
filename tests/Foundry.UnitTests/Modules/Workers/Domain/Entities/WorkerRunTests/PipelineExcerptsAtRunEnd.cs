using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.Entities.WorkerRunTests;

public sealed class PipelineExcerptsAtRunEnd
{
    private const string PipelineUrl = "https://gitlab.example.com/acme/app/-/pipelines/41";

    private static readonly CommitSha Commit = CommitSha.From("0123456789abcdef0123456789abcdef01234567");

    private static readonly DateTimeOffset ExitedAt = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private static readonly BranchName Branch = BranchName.From("review/7-head");

    public static TheoryData<string> Endings =>
    [
        "StartingRun.CompleteCarried",
        "StartingRun.Fail",
        "ActiveRun.Complete",
        "ActiveRun.Fail",
        "PublishingRun.Complete",
        "PublishingRun.Fail",
        "PublishFailedRun.Discard",
    ];

    public static TheoryData<string> UnfinishedStates => ["StartingRun", "ActiveRun", "PublishingRun", "PublishFailedRun"];

    private static SuppliedReviewFacts FactsWith(PipelineFacts? pipeline)
    {
        SuppliedReviewFacts facts = new(
            PullRequestUrl.From("https://gitlab.example.com/acme/app/-/merge_requests/7"),
            Commit,
            PatchId.From("abcdef0123456789abcdef0123456789abcdef01"),
            [ClassifiedPath.Of(new ChangedPath(ChangeStatus.Modified, "src/a.cs"))],
            [new AcceptanceCriterion(1, "The build passes.")],
            [new AddedLineRange("src/a.cs", 3, 5)],
            checksPassed: true);

        return pipeline is null ? facts : facts.WithPipeline(pipeline);
    }

    private static PipelineFacts.Read PipelineWith(PipelineJobLog buildLog, PipelineJobLog testLog) =>
        new(
            PipelineUrl,
            Commit,
            [
                new PipelineJob("build", "success", "https://gitlab.example.com/acme/app/-/jobs/1", buildLog),
                new PipelineJob("test", "failed", "https://gitlab.example.com/acme/app/-/jobs/2", testLog),
                new PipelineJob("lint", "success", null, new PipelineJobLog.OmittedByCap()),
                new PipelineJob("deploy", "skipped", null, new PipelineJobLog.Unreadable()),
            ]);

    private static StartingRun StartingWith(SuppliedReviewFacts facts)
    {
        StartingRun starting = StartingRun.Begin(IssueId.New(), WorkerRunId.New(), WorkerRole.Review);
        starting.RecordSuppliedReviewFacts(facts);
        return starting;
    }

    private static ActiveRun ActiveWith(SuppliedReviewFacts facts) =>
        StartingWith(facts).Activate(ContainerId.From("container-1"), Branch, MonitoredRepositoryId.New());

    private static PublishingRun PublishingWith(SuppliedReviewFacts facts) =>
        ActiveWith(facts).BeginPublishing(
            new RunExit(0, OomKilled: false, RunStopReason.Exited, ExitedAt),
            containerOutput: "log tail",
            RunVerdict.Done([]),
            new RunPullRequestText("Review", new RunPullRequestDescription(null, ["Body"], ["dotnet test: passed."], [], null)));

    private static PublishFailedRun PublishFailedWith(SuppliedReviewFacts facts) =>
        PublishingWith(facts).FailPublish("refused", transient: false, ExitedAt);

    private static RecordedReviewVerdict CarriedApproval() =>
        new(
            "Summary.",
            [],
            [],
            [],
            new ReviewTests(ReviewTestsAssessment.Adequate, "Covered.", []),
            ReviewVerdictOutcome.Approved,
            Commit.Value,
            "abcdef0123456789abcdef0123456789abcdef01",
            CarriedFrom: new ReviewCarry(WorkerRunId.New(), "fedcba9876543210fedcba9876543210fedcba98"));

    private static WorkerRun End(string ending, SuppliedReviewFacts facts) => ending switch
    {
        "StartingRun.CompleteCarried" => StartingWith(facts).CompleteCarried(CarriedApproval()),
        "StartingRun.Fail" => StartingWith(facts).Fail(new FailureReason.ContainerError("docker down")),
        "ActiveRun.Complete" => ActiveWith(facts).Complete(0, branchName: null, pullRequestUrl: null),
        "ActiveRun.Fail" => ActiveWith(facts).Fail(new FailureReason.ContainerError("docker down"), branchNameOrNull: null),
        "PublishingRun.Complete" => PublishingWith(facts).Complete(0, Branch, pullRequestUrl: null),
        "PublishingRun.Fail" => PublishingWith(facts).Fail(new FailureReason.ContainerError("provider down"), Branch),
        "PublishFailedRun.Discard" => PublishFailedWith(facts).Discard(),
        _ => throw new ArgumentOutOfRangeException(nameof(ending), ending, "Unknown run ending."),
    };

    private static WorkerRun Unfinished(string state, SuppliedReviewFacts facts) => state switch
    {
        "StartingRun" => StartingWith(facts),
        "ActiveRun" => ActiveWith(facts),
        "PublishingRun" => PublishingWith(facts),
        "PublishFailedRun" => PublishFailedWith(facts),
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown run state."),
    };

    [Theory]
    [MemberData(nameof(Endings))]
    public void WhenTheRunEnds_EveryExcerptInItsFactsIsDiscarded(string ending)
    {
        // Arrange
        SuppliedReviewFacts facts = FactsWith(PipelineWith(
            new PipelineJobLog.Excerpt("Build succeeded.\n"),
            new PipelineJobLog.Excerpt("Failed: 1, Passed: 811\n")));

        // Act
        WorkerRun ended = End(ending, facts);

        // Assert
        PipelineFacts.Read pipeline = ended.SuppliedReviewFacts.ShouldNotBeNull().Pipeline.ShouldBeOfType<PipelineFacts.Read>();
        pipeline.Jobs.Select(job => job.Log).ShouldBe(
            [new PipelineJobLog.Discarded(), new PipelineJobLog.Discarded(), new PipelineJobLog.OmittedByCap(), new PipelineJobLog.Unreadable()]);
    }

    [Theory]
    [MemberData(nameof(Endings))]
    public void WhenTheRunEnds_EveryOtherFactIsKept(string ending)
    {
        // Arrange
        SuppliedReviewFacts facts = FactsWith(PipelineWith(
            new PipelineJobLog.Excerpt("Build succeeded.\n"),
            new PipelineJobLog.Excerpt("Failed: 1, Passed: 811\n")));

        // Act
        WorkerRun ended = End(ending, facts);

        // Assert
        ended.SuppliedReviewFacts.ShouldBe(
            FactsWith(PipelineWith(new PipelineJobLog.Discarded(), new PipelineJobLog.Discarded())));
    }

    [Theory]
    [MemberData(nameof(Endings))]
    public void WhenTheRunEndsWithAnUnreadablePipeline_ItsFactsAreKept(string ending)
    {
        // Arrange
        SuppliedReviewFacts facts = FactsWith(new PipelineFacts.Unreadable("The pull request has no pipeline on its head commit."));

        // Act
        WorkerRun ended = End(ending, facts);

        // Assert
        ended.SuppliedReviewFacts.ShouldBe(facts);
    }

    [Theory]
    [MemberData(nameof(Endings))]
    public void WhenTheRunEndsWithNoPipeline_ItsFactsAreKept(string ending)
    {
        // Arrange
        SuppliedReviewFacts facts = FactsWith(pipeline: null);

        // Act
        WorkerRun ended = End(ending, facts);

        // Assert
        ended.SuppliedReviewFacts.ShouldBe(facts);
    }

    [Theory]
    [MemberData(nameof(UnfinishedStates))]
    public void WhileTheRunHasNotEnded_ItsFactsKeepTheExcerpts(string state)
    {
        // Arrange
        SuppliedReviewFacts facts = FactsWith(PipelineWith(
            new PipelineJobLog.Excerpt("Build succeeded.\n"),
            new PipelineJobLog.Excerpt("Failed: 1, Passed: 811\n")));

        // Act
        WorkerRun run = Unfinished(state, facts);

        // Assert
        run.SuppliedReviewFacts.ShouldBe(facts);
    }
}
