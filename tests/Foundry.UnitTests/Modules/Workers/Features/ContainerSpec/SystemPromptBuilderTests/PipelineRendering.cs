using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.ContainerSpec.SystemPromptBuilderTests;

public sealed class PipelineRendering
{
    private const string PipelineUrl = "https://gitlab.example.com/acme/app/-/pipelines/41";
    private static readonly CommitSha Commit = CommitSha.From("0123456789abcdef0123456789abcdef01234567");
    private static readonly IssueContent Issue = new("Add retry", "Retry webhook delivery.", [], SpecHashFixtures.Any);

    private static readonly PipelineFacts.Read Pipeline = new(
        PipelineUrl,
        Commit,
        [
            new PipelineJob("build", "success", "https://gitlab.example.com/acme/app/-/jobs/1", new PipelineJobLog.Excerpt("Build succeeded.\n")),
            new PipelineJob("test <unit>", "failed", null, new PipelineJobLog.Unreadable()),
            new PipelineJob("lint", "skipped", null, new PipelineJobLog.OmittedByCap()),
        ]);

    private static string BuildReviewPrompt(PipelineFacts pipeline)
    {
        SuppliedReviewFacts facts = SuppliedReviewFacts.Compute(
            PullRequestUrl.From("https://gitlab.example.com/acme/app/-/merge_requests/7"),
            Commit,
            new ReviewPacketFacts([new ChangedPath(ChangeStatus.Modified, "src/a.cs")], patchId: null),
            issueBody: null,
            checksPassed: true).WithPipeline(pipeline);

        return SystemPromptBuilder.BuildRestricted(
                "Principles.",
                42,
                "You are reviewing issue #{issueNumber}.\n\n{issueContent}",
                Issue,
                Toolchain.Unrecorded,
                review: new ReviewPromptInput(facts, new LivePullRequestBody.Read("Adds retries.")))
            .ShouldBeOfType<Result<string>.Success>().Value;
    }

    private static string BuildRevisionPrompt(PipelineInput? pipeline) =>
        SystemPromptBuilder.Build(
                "Principles.",
                42,
                "You are implementing issue #{issueNumber}.\n\n{issueContent}",
                new DispatchContext.Revision(
                    "feat/42-add-retry",
                    "https://gitlab.example.com/acme/app/-/merge_requests/7",
                    new RevisionTrigger.InputProvided()),
                Issue,
                timeoutMinutes: 120,
                toolchain: ToolchainFixtures.With(docker: false, csharpLs: false), defaultBranchHead: CommitShaFixtures.DefaultBranchHead,
                pipeline: pipeline)
            .ShouldBeOfType<Result<string>.Success>().Value;

    [Fact]
    public void WhenAReviewIsSuppliedAPipeline_ThePromptShowsItsUrlAndEveryJobsStatusAndLogFile()
    {
        // Act
        string prompt = BuildReviewPrompt(Pipeline);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("### CI pipeline\n\nPipeline: " + PipelineUrl + "\nCommit: " + Commit.Value),
            () => prompt.ShouldContain("| build | success | https://gitlab.example.com/acme/app/-/jobs/1 | /handoff/in/review/pipeline/1-build.log |"),
            () => prompt.ShouldContain("| test &lt;unit&gt; | failed | none | could not be read |"),
            () => prompt.ShouldContain("| lint | skipped | none | omitted: cap of 20 reached |"),
            () => prompt.ShouldContain("/handoff/in/review/pipeline/pipeline.json"),
            () => prompt.ShouldContain(SystemPromptBuilder.ReviewPipelineUseText));
    }

    [Fact]
    public void WhenAReviewsPipelineCouldNotBeRead_ThePromptSaysSoAndListsNoJobs()
    {
        // Act
        string prompt = BuildReviewPrompt(new PipelineFacts.Unreadable("The pull request has no pipeline on its head commit."));

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("### CI pipeline\n\nThe CI pipeline could not be read (The pull request has no pipeline on its head commit.)"),
            () => prompt.ShouldNotContain("<pipeline-jobs>"));
    }

    [Fact]
    public void WhenARevisionIsSuppliedAPipeline_ThePromptOffersItsUrlForThePullRequestDescription()
    {
        // Act
        string prompt = BuildRevisionPrompt(PipelineInput.From(Pipeline, PipelineInput.RevisionDirectory));

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("## CI pipeline\n\nPipeline: " + PipelineUrl),
            () => prompt.ShouldContain("| build | success | https://gitlab.example.com/acme/app/-/jobs/1 | /handoff/in/pipeline/1-build.log |"),
            () => prompt.ShouldContain(SystemPromptBuilder.RevisionPipelineUseText));
    }

    [Fact]
    public void WhenARevisionIsSuppliedNoPipeline_ThePromptHasNoPipelineSection()
    {
        // Act
        string prompt = BuildRevisionPrompt(pipeline: null);

        // Assert
        prompt.ShouldNotContain("## CI pipeline");
    }
}
