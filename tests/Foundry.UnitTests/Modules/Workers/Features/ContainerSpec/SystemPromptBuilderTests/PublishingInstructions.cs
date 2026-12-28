using System.Globalization;
using System.Text.RegularExpressions;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.ContainerSpec.SystemPromptBuilderTests;

// Foundry publishes worker runs (ADR 0100): the agent commits, and no implement prompt may still ask it to push, open a
// pull request or watch checks.
public sealed class PublishingInstructions
{
    private const string Principles = "PRINCIPLES_MARKER Engineering principles.";
    private const string Template = "You are implementing issue #{issueNumber}.\n\n{issueContent}";
    private static readonly IssueContent Issue = new("Fix the bug", "The bug body.", [], SpecHashFixtures.Any);

    public static TheoryData<string> Variants => [.. ContextsByVariant.Keys];

    private static readonly IReadOnlyDictionary<string, DispatchContext> ContextsByVariant =
        new Dictionary<string, DispatchContext>(StringComparer.Ordinal)
        {
            ["fresh"] = new DispatchContext.Fresh("feat/1-fix"),
            ["continuation"] = new DispatchContext.Continuation("feat/1-fix", "Container timed out."),
            ["review-feedback"] = new DispatchContext.Revision(
                "feat/1-fix",
                "https://github.com/org/repo/pull/1",
                new RevisionTrigger.ReviewFeedback([new ReviewComment("Please add tests.")], 0, null)),
            ["failed-checks"] = new DispatchContext.Revision(
                "feat/1-fix",
                "https://github.com/org/repo/pull/1",
                new RevisionTrigger.FailedChecks([new FailingCheck("ci/build", "failure", null)])),
            ["rebase-conflict"] = new DispatchContext.Revision(
                "feat/1-fix",
                "https://github.com/org/repo/pull/1",
                new RevisionTrigger.RebaseConflict()),
            ["input-provided"] = new DispatchContext.Revision(
                "feat/1-fix",
                "https://github.com/org/repo/pull/1",
                new RevisionTrigger.InputProvided()),
            ["spec-changed"] = new DispatchContext.Revision(
                "feat/1-fix",
                "https://github.com/org/repo/pull/1",
                new RevisionTrigger.SpecChanged()),
        };

    private static readonly string[] RemovedPhrases =
    [
        "gh pr checks",
        "glab ci status",
        "gh run view",
        "glab ci trace",
        "git fetch origin",
        "fix push",
        "push to the same branch",
        "push your changes",
        "push the branch",
        "check out and push",
        "do not create a new PR",
        "do not create a new one",
        "open (or reuse) the pull request",
        "drive the PR's checks green",
        "drive its checks green",
        "watch its checks",
        "Branch restriction",
        "Push only to the branch Foundry provides",
        "force push",
        "force-push",
        "rewrite git history",
        "Do not post comments, reviews, or replies on your own pull request",
    ];

    [Theory]
    [MemberData(nameof(Variants))]
    public void WhenAnyImplementPromptIsBuilt_ItCarriesNoPushPullRequestOrChecksInstruction(string variant)
    {
        // Act
        string prompt = BuildPrompt(variant);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            RemovedPhrases
                .Select<string, Action>(phrase => () => prompt.ShouldNotContain(phrase, Case.Insensitive))
                .ToArray());
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public void WhenAnyImplementPromptIsBuilt_ItTellsTheAgentToCommitAndThatFoundryPublishes(string variant)
    {
        // Act
        string prompt = BuildPrompt(variant);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain(SystemPromptBuilder.PublishingSectionMarker),
            () => prompt.ShouldContain("Commit your work on the provided branch"),
            () => prompt.ShouldContain("Foundry pushes the branch and opens or updates the pull request"));
    }

    // ADR 0101: a merge commit leaves the pull request unmergeable on a rebase-only or linear-history repository.
    [Theory]
    [MemberData(nameof(Variants))]
    public void WhenAnyImplementPromptIsBuilt_ItTellsTheAgentToCatchUpOnlyByRebase(string variant)
    {
        // Act
        string prompt = BuildPrompt(variant);

        // Assert
        prompt.ShouldContain(
            "Catch the branch up with the default branch only by `git rebase origin/HEAD`, never by merging it.");
    }


    [Theory]
    [MemberData(nameof(Variants))]
    public void WhenAnyImplementPromptIsBuilt_ItAsksForADescriptionOfTheWholeBranch(string variant)
    {
        // Act
        string prompt = BuildPrompt(variant);

        // Assert
        prompt.ShouldContain(
            "- `pullRequest` describes the whole change on the branch as it stands after your commits, not only this run's commits. It repeats every `attention` item that still applies, because Foundry may replace the pull request description with it.");
    }
    [Theory]
    [MemberData(nameof(Variants))]
    public void WhenAnyImplementPromptIsBuilt_ItNoLongerForbidsRebasing(string variant)
    {
        // Act
        string prompt = BuildPrompt(variant);

        // Assert
        prompt.ShouldNotContain("do not rebase", Case.Insensitive);
    }

    [Fact]
    public void WhenBuilt_ThePreambleKeepsOnlyTheScopeRestriction()
    {
        // Assert
        SystemPromptBuilder.SafetyPreamble.ShouldSatisfyAllConditions(
            () => SystemPromptBuilder.SafetyPreamble.ShouldContain("- Scope restriction: Only modify files relevant to the issue."),
            () => SystemPromptBuilder.SafetyPreamble.ShouldNotContain("push", Case.Insensitive),
            () => SystemPromptBuilder.SafetyPreamble.ShouldNotContain("pull request", Case.Insensitive),
            () => SystemPromptBuilder.SafetyPreamble.ShouldNotContain("history", Case.Insensitive));
    }

    [Fact]
    public void WhenInstallsDocker_ThePrePrSectionHasNoPushOrPullRequestWording()
    {
        // Act
        string section = PrePrSection.Extract(BuildPrompt("fresh", hasDocker: true));

        // Assert
        section.ShouldSatisfyAllConditions(
            () => section.ShouldNotContain("push", Case.Insensitive),
            () => section.ShouldNotContain("pull request", Case.Insensitive),
            () => section.ShouldNotContain("pull-request", Case.Insensitive),
            () => section.ShouldNotContain(" PR", Case.Sensitive));
    }

    [Fact]
    public void WhenInstallsDocker_ThePrePrSectionKeepsTheLocalTestGateAndTheCommitFirstRule()
    {
        // Act
        string section = PrePrSection.Extract(BuildPrompt("fresh", hasDocker: true));

        // Assert
        int commitIndex = section.IndexOf(PrePrSection.CommitInstruction, StringComparison.Ordinal);
        int exitIndex = section.IndexOf(PrePrSection.NothingToPublishExit, StringComparison.Ordinal);
        int testIndex = section.IndexOf("Then run the tests that exercise the code this branch changes", StringComparison.Ordinal);
        section.ShouldSatisfyAllConditions(
            () => commitIndex.ShouldBeGreaterThan(-1),
            () => exitIndex.ShouldBeGreaterThan(commitIndex),
            () => testIndex.ShouldBeGreaterThan(exitIndex),
            () => section.ShouldContain("DOCKER_HOST"));
    }

    [Theory]
    [InlineData("fresh")]
    [InlineData("review-feedback")]
    public void WhenBuilt_ThePublishingSectionStatesTheDiffGateRule(string variant)
    {
        // Act
        string prompt = BuildPrompt(variant);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("Foundry's diff gate reverts every file you add or change that is binary or larger than 5 MiB. Git detects binary by a NUL byte in a file's first 8000 bytes"),
            () => prompt.ShouldContain("or compiled output. Text formats such as SVG, CSS or JSON pass."),
            () => prompt.ShouldContain("Do not commit such a file."),
            () => prompt.ShouldContain("`- [ ] A person commits <path> before merge`. Put the file's source, size and sha256 (when known) in `notes`"),
            () => prompt.ShouldContain("Never commit again a file that a `chore: revert files blocked by the Foundry diff gate` commit on the branch reverted; carry its `attention` item instead."));
    }

    [Fact]
    public void WhenBuilt_TheDiffGateConstantsMatchThePublisherScript()
    {
        // Arrange
        string script = File.ReadAllText(Path.Combine(RepositoryRoot.WorkersDirectory, "publisher", "publisher.sh"));
        Match bytes = Regex.Match(script, @"^DIFF_GATE_MAX_FILE_BYTES=(\d+)\s*$", RegexOptions.Multiline);
        Match subject = Regex.Match(script, "^DIFF_GATE_REVERT_SUBJECT=\"([^\"]+)\"\\s*$", RegexOptions.Multiline);

        // Assert
        (bytes.Success && subject.Success).ShouldBeTrue();
        SystemPromptBuilder.DiffGateMaxFileBytes.ShouldBe(long.Parse(bytes.Groups[1].Value, CultureInfo.InvariantCulture));
        SystemPromptBuilder.DiffGateRevertSubject.ShouldBe(subject.Groups[1].Value);
    }

    [Fact]
    public void WhenBuilt_ThePublishingSectionCarriesTheTimeoutBudget()
    {
        // Act
        Result<string> result = SystemPromptBuilder.Build(
            Principles, 1, Template, ContextsByVariant["fresh"], Issue,
            timeoutMinutes: 90, toolchain: ToolchainFixtures.With(docker: false, csharpLs: false), defaultBranchHead: CommitShaFixtures.DefaultBranchHead);
        string prompt = result.ShouldBeOfType<Result<string>.Success>().Value;

        // Assert
        prompt.ShouldContain("roughly 90 minutes of wall-clock budget");
    }

    private static readonly CommitSha DefaultBranchHead = CommitSha.From("9aaa1d3" + new string('0', 33));

    [Theory]
    [InlineData("fresh")]
    [InlineData("review-feedback")]
    [InlineData("rebase-conflict")]
    public void WhenBuilt_ThePromptStatesOriginHeadAndForbidsFetching(string variant)
    {
        // Act
        string prompt = BuildPrompt(variant);

        // Assert
        prompt.ShouldContain(SystemPromptBuilder.RenderNoFetchFact(DefaultBranchHead.Value));
    }

    [Fact]
    public void WhenBuiltForRebaseConflict_TheConflictSectionCarriesTheStatement()
    {
        // Act
        string prompt = BuildPrompt("rebase-conflict");

        // Assert
        string section = prompt[prompt.IndexOf(SystemPromptBuilder.RebaseConflictSectionMarker, StringComparison.Ordinal)..];
        section.ShouldContain(SystemPromptBuilder.RenderNoFetchFact(DefaultBranchHead.Value));
    }

    private static string BuildPrompt(string variant, bool hasDocker = true)
    {
        Result<string> result = SystemPromptBuilder.Build(
            Principles,
            1,
            Template,
            ContextsByVariant[variant],
            Issue,
            timeoutMinutes: 120,
            toolchain: ToolchainFixtures.With(docker: hasDocker, csharpLs: true),
            clarifications: [new Clarification.Asked([new InputQuestion.Legacy("Which?", "Context.", "This one.")], ClarificationInput.FromComments("This one."), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, [])],
            defaultBranchHead: DefaultBranchHead);

        return result.ShouldBeOfType<Result<string>.Success>().Value;
    }
}

/// <summary>Cuts the pre-PR section out of a built prompt: from its marker to the publishing section that follows it.</summary>
internal static class PrePrSection
{
    internal const string CommitInstruction =
        "First, commit every change you made for the issue on the provided branch, leaving out scratch and generated files.";

    internal const string NothingToPublishExit =
        "If the branch still has no commits beyond the default branch after that commit, there is nothing to publish: report that and exit.";

    public static string Extract(string prompt)
    {
        int start = prompt.IndexOf(SystemPromptBuilder.PrePrSectionMarker, StringComparison.Ordinal);
        start.ShouldBeGreaterThan(-1);
        int end = prompt.IndexOf(SystemPromptBuilder.PublishingSectionMarker, start, StringComparison.Ordinal);
        end.ShouldBeGreaterThan(start);
        return prompt[start..end];
    }
}
