using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.ContainerSpec.SystemPromptBuilderTests;

public sealed class ChecksScriptSection
{
    private const string Principles = "Engineering principles.";
    private const string Template = "You are implementing issue #{issueNumber}.\n\n{issueContent}";
    private const string Branch = "feat/42-add-retry";
    private const string PullRequestUrl = "https://github.com/owner/repo/pull/7";
    private static readonly IssueContent Issue = new("Add retry", "Retry failed calls.", [], SpecHashFixtures.Any);

    public static TheoryData<string> FullRunKinds() =>
    [
        IssueSummary.FreshRunKind,
        IssueSummary.ContinuationRunKind,
        IssueSummary.ReviewFixRunKind,
        IssueSummary.FindingsFixRunKind,
        IssueSummary.ChecksFixRunKind,
        IssueSummary.ConflictFixRunKind,
        IssueSummary.InputResumeRunKind,
        SpecChangedRunKind,
    ];

    // Input resume after a rewritten issue: a second dispatch context with the input_resume run kind.
    private const string SpecChangedRunKind = "input_resume:spec_changed";

    [Theory]
    [MemberData(nameof(FullRunKinds))]
    public void WhenChecksAreRunByFoundry_IncludesTheSectionForEveryRunKind(string runKind)
    {
        // Act
        string prompt = BuildPrompt(ContextOf(runKind), checksRunByFoundry: true);

        // Assert
        prompt.ShouldContain(SystemPromptBuilder.ChecksScriptSectionMarker);
    }

    [Theory]
    [MemberData(nameof(FullRunKinds))]
    public void WhenChecksAreNotRunByFoundry_LeavesThePromptAsWithoutTheFlag(string runKind)
    {
        // Act
        string withFlagOff = BuildPrompt(ContextOf(runKind), checksRunByFoundry: false);

        // Assert
        withFlagOff.ShouldSatisfyAllConditions(
            () => withFlagOff.ShouldNotContain(SystemPromptBuilder.ChecksScriptSectionMarker),
            () => withFlagOff.ShouldNotContain(ChecksScript.Path),
            () => withFlagOff.ShouldBe(BuildPromptWithoutTheFlag(ContextOf(runKind))));
    }

    [Fact]
    public void WhenIncluded_TellsTheAgentToAddKeepAndRunTheScript()
    {
        // Act
        string prompt = BuildPrompt(new DispatchContext.Fresh(Branch), checksRunByFoundry: true);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("Foundry decides this pull request's checks by running `.foundry/checks.sh` from its head commit"),
            () => prompt.ShouldContain("Without it, the issue never merges automatically."),
            () => prompt.ShouldContain("If `.foundry/checks.sh` is missing, add it to build, test and lint the repository."),
            () => prompt.ShouldContain("Use an existing CI workflow under `.github/workflows/` as the guide"),
            () => prompt.ShouldContain("derive the commands from the repository when there is none"),
            () => prompt.ShouldContain("Keep it current when your change adds or changes a build, test or lint step."),
            () => prompt.ShouldContain("It runs with `bash` from the repository root in this worker image, with no provider token and no Claude credential."),
            () => prompt.ShouldContain("A tool it needs that is missing must make it exit 127; never skip a step."),
            () => prompt.ShouldContain("Foundry's run of this script counts as the CI that runs the whole test suite. Run `bash .foundry/checks.sh` yourself only when this run adds or changes it, and fix the failures it reports."));
    }

    [Theory]
    [MemberData(nameof(FullRunKinds))]
    public void WhenTheImageHasDocker_EveryFullRunKindSelectsTestsByChange(string runKind)
    {
        // Act
        string prompt = BuildPrompt(ContextOf(runKind), checksRunByFoundry: false, ToolchainFixtures.With(docker: true));

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("Then run the tests that exercise the code this branch changes"),
            () => prompt.ShouldNotContain("full test suite"));
    }

    [Fact]
    public void WhenIncludedOnADockerImage_PrecedesThePrePrSection()
    {
        // Act
        string prompt = BuildPrompt(new DispatchContext.Fresh(Branch), checksRunByFoundry: true, ToolchainFixtures.With(docker: true));

        // Assert
        prompt.IndexOf(SystemPromptBuilder.ChecksScriptSectionMarker, StringComparison.Ordinal)
            .ShouldBeLessThan(prompt.IndexOf(SystemPromptBuilder.PrePrSectionMarker, StringComparison.Ordinal));
    }

    [Fact]
    public void WhenIncluded_PrecedesThePublishingSection()
    {
        // Act
        string prompt = BuildPrompt(new DispatchContext.Fresh(Branch), checksRunByFoundry: true);

        // Assert
        prompt.IndexOf(SystemPromptBuilder.ChecksScriptSectionMarker, StringComparison.Ordinal)
            .ShouldBeLessThan(prompt.IndexOf(SystemPromptBuilder.PublishingSectionMarker, StringComparison.Ordinal));
    }

    private static DispatchContext ContextOf(string runKind) => runKind switch
    {
        IssueSummary.FreshRunKind => new DispatchContext.Fresh(Branch),
        IssueSummary.ContinuationRunKind => new DispatchContext.Continuation(Branch),
        IssueSummary.ReviewFixRunKind => Revision(new RevisionTrigger.ReviewFeedback([new ReviewComment("Tighten the retry.")], 0, null)),
        IssueSummary.FindingsFixRunKind => Revision(new RevisionTrigger.ReviewFindings([], [], ReviewTestsAssessment.Adequate, "Covered.")),
        IssueSummary.ChecksFixRunKind => Revision(new RevisionTrigger.FailedChecks([new FailingCheck("build", "failure", null)])),
        IssueSummary.ConflictFixRunKind => Revision(new RevisionTrigger.RebaseConflict()),
        IssueSummary.InputResumeRunKind => Revision(new RevisionTrigger.InputProvided()),
        SpecChangedRunKind => Revision(new RevisionTrigger.SpecChanged()),
        _ => throw new ArgumentOutOfRangeException(nameof(runKind), runKind, "Not a full run kind."),
    };

    private static DispatchContext.Revision Revision(RevisionTrigger trigger) => new(Branch, PullRequestUrl, trigger);

    private static string BuildPrompt(DispatchContext context, bool checksRunByFoundry, Toolchain? toolchain = null) =>
        SystemPromptBuilder.Build(
                Principles,
                42,
                Template,
                context,
                Issue,
                timeoutMinutes: 120,
                toolchain: toolchain ?? ToolchainFixtures.With(),
                defaultBranchHead: CommitShaFixtures.DefaultBranchHead,
                checksRunByFoundry: checksRunByFoundry)
            .ShouldBeOfType<Result<string>.Success>().Value;

    private static string BuildPromptWithoutTheFlag(DispatchContext context) =>
        SystemPromptBuilder.Build(
                Principles,
                42,
                Template,
                context,
                Issue,
                timeoutMinutes: 120,
                toolchain: ToolchainFixtures.With(),
                defaultBranchHead: CommitShaFixtures.DefaultBranchHead)
            .ShouldBeOfType<Result<string>.Success>().Value;
}
