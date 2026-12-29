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

public sealed class PullRequestScreenshots
{
    private const string Principles = "Engineering principles.";
    private const string Template = "You are implementing issue #{issueNumber}.\n\n{issueContent}";
    private const string Branch = "feat/42-fix-the-layout";
    private const string PullRequestUrl = "https://github.com/owner/repo/pull/7";
    private static readonly IssueContent Issue = new("Fix the layout", "The cards have unequal heights.", [], SpecHashFixtures.Any);

    // The seven implement run kinds, keyed by the IssueSummary run-kind token each dispatch context maps to.
    public static TheoryData<string> ImplementRunKinds() =>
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
    [MemberData(nameof(ImplementRunKinds))]
    public void WhenRequiredOnABrowserImage_IncludesTheSectionOnlyForRunKindsThatCanChangeTheUi(string runKind)
    {
        // Arrange
        bool expected = runKind is not IssueSummary.ChecksFixRunKind and not IssueSummary.ConflictFixRunKind;

        // Act
        string prompt = BuildPrompt(ContextOf(runKind), BrowserImage, ScreenshotRequirement.Required);

        // Assert
        prompt.Contains(SystemPromptBuilder.PullRequestScreenshotsSectionMarker, StringComparison.Ordinal).ShouldBe(expected);
    }

    [Theory]
    [MemberData(nameof(ImplementRunKinds))]
    public void WhenNotRequired_OmitsTheSectionForEveryRunKind(string runKind)
    {
        // Act
        string prompt = BuildPrompt(ContextOf(runKind), BrowserImage, ScreenshotRequirement.None);

        // Assert
        prompt.ShouldNotContain(SystemPromptBuilder.PullRequestScreenshotsSectionMarker);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void WhenRequiredButTheToolchainLacksEitherTool_OmitsTheSection(bool chromium, bool playwrightCore)
    {
        // Act
        string prompt = BuildPrompt(
            new DispatchContext.Fresh(Branch),
            ToolchainFixtures.With(chromium: chromium, playwrightCore: playwrightCore),
            ScreenshotRequirement.Required);

        // Assert
        prompt.ShouldNotContain(SystemPromptBuilder.PullRequestScreenshotsSectionMarker);
    }

    [Fact]
    public void WhenTheRequirementIsNotPassed_ReadsItAsNone()
    {
        // Act
        string prompt = SystemPromptBuilder.Build(
                Principles,
                42,
                Template,
                new DispatchContext.Fresh(Branch),
                Issue,
                timeoutMinutes: 120,
                toolchain: BrowserImage, defaultBranchHead: CommitShaFixtures.DefaultBranchHead)
            .ShouldBeOfType<Result<string>.Success>().Value;

        // Assert
        prompt.ShouldNotContain(SystemPromptBuilder.PullRequestScreenshotsSectionMarker);
    }

    [Fact]
    public void WhenTheRunIsRestricted_OmitsTheSection()
    {
        // Act
        string prompt = SystemPromptBuilder.BuildRestricted(Principles, 42, Template, Issue, BrowserImage)
            .ShouldBeOfType<Result<string>.Success>().Value;

        // Assert
        prompt.ShouldNotContain(SystemPromptBuilder.PullRequestScreenshotsSectionMarker);
    }

    [Fact]
    public void WhenIncluded_TellsTheAgentWhereAndWhatToAttach()
    {
        // Act
        string prompt = BuildPrompt(new DispatchContext.Fresh(Branch), BrowserImage, ScreenshotRequirement.Required);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("`/handoff/out/screenshots/`"),
            () => prompt.ShouldContain("`^[a-z0-9][a-z0-9-]{0,62}\\.png$`"),
            () => prompt.ShouldContain("`pullRequest.screenshots`"),
            () => prompt.ShouldContain("at most 120 characters"),
            () => prompt.ShouldContain("a before and an after image of each changed page or component at the narrowest and widest widths the layout supports"),
            () => prompt.ShouldContain("When an acceptance criterion lists the images it wants, attach exactly those."),
            () => prompt.ShouldContain("Render only the locally built app."),
            () => prompt.ShouldContain("Use fixture, seed or mock data, never real credentials or personal data."),
            () => prompt.ShouldContain("Do not capture error overlays that show configuration."));
    }

    [Fact]
    public void WhenIncluded_TellsTheAgentToSayWhyWhenItAttachesNone()
    {
        // Act
        string prompt = BuildPrompt(new DispatchContext.Fresh(Branch), BrowserImage, ScreenshotRequirement.Required);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("When you attach no screenshots, give `pullRequest.screenshotsSkipped`: one line of at most 200 characters."),
            () => prompt.ShouldContain("Name the step that failed, or say that this run changed no rendered UI."),
            () => prompt.ShouldContain("Foundry checks your verdict and resumes the run once"));
    }

    [Fact]
    public void WhenIncluded_FollowsTheRenderingSection()
    {
        // Act
        string prompt = BuildPrompt(new DispatchContext.Fresh(Branch), BrowserImage, ScreenshotRequirement.Required);

        // Assert
        prompt.IndexOf(SystemPromptBuilder.PullRequestScreenshotsSectionMarker, StringComparison.Ordinal)
            .ShouldBeGreaterThan(prompt.IndexOf(SystemPromptBuilder.RenderingUiChangesSectionMarker, StringComparison.Ordinal));
    }

    private static Toolchain BrowserImage => ToolchainFixtures.With(chromium: true, playwrightCore: true);

    private static DispatchContext ContextOf(string runKind) => runKind switch
    {
        IssueSummary.FreshRunKind => new DispatchContext.Fresh(Branch),
        IssueSummary.ContinuationRunKind => new DispatchContext.Continuation(Branch),
        IssueSummary.ReviewFixRunKind => Revision(new RevisionTrigger.ReviewFeedback([new ReviewComment("Tighten the gap.")], 0, null)),
        IssueSummary.FindingsFixRunKind => Revision(new RevisionTrigger.ReviewFindings([], [], ReviewTestsAssessment.Adequate, "Covered.")),
        IssueSummary.ChecksFixRunKind => Revision(new RevisionTrigger.FailedChecks([new FailingCheck("build", "failure", null)])),
        IssueSummary.ConflictFixRunKind => Revision(new RevisionTrigger.RebaseConflict()),
        IssueSummary.InputResumeRunKind => Revision(new RevisionTrigger.InputProvided()),
        SpecChangedRunKind => Revision(new RevisionTrigger.SpecChanged()),
        _ => throw new ArgumentOutOfRangeException(nameof(runKind), runKind, "Not an implement run kind."),
    };

    private static DispatchContext.Revision Revision(RevisionTrigger trigger) => new(Branch, PullRequestUrl, trigger);

    private static string BuildPrompt(DispatchContext context, Toolchain toolchain, ScreenshotRequirement screenshots) =>
        SystemPromptBuilder.Build(
                Principles,
                42,
                Template,
                context,
                Issue,
                timeoutMinutes: 120,
                toolchain: toolchain, defaultBranchHead: CommitShaFixtures.DefaultBranchHead,
                screenshots: screenshots)
            .ShouldBeOfType<Result<string>.Success>().Value;
}
