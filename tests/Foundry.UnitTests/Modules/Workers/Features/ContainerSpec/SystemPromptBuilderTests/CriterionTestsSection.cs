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

public sealed class CriterionTestsSection
{
    private const string Principles = "Engineering principles.";
    private const string Template = "You are implementing issue #{issueNumber}.\n\n{issueContent}";
    private const string Branch = "feat/42-add-retry";
    private const string PullRequestUrl = "https://github.com/owner/repo/pull/7";
    private static readonly IssueContent Issue = new("Add retry", "Retry webhook delivery.", [], SpecHashFixtures.Any);

    private static readonly AcceptanceCriterion[] Criteria =
    [
        new(1, "Retries back off & stop after 3 tries"),
        new(2, "The log names <each> attempt"),
    ];

    public static TheoryData<string> OwingRunKinds() =>
    [
        IssueSummary.FreshRunKind,
        IssueSummary.ContinuationRunKind,
        IssueSummary.ReviewFixRunKind,
        IssueSummary.FindingsFixRunKind,
        IssueSummary.InputResumeRunKind,
        SpecChangedRunKind,
    ];

    public static TheoryData<string> ExemptRunKinds() =>
    [
        IssueSummary.ChecksFixRunKind,
        IssueSummary.ConflictFixRunKind,
    ];

    private const string SpecChangedRunKind = "input_resume:spec_changed";

    [Fact]
    public void WhenTheIssueHasCriteria_ListsThemByIdInOrderAsEncodedData()
    {
        // Act
        string prompt = BuildPrompt(new DispatchContext.Fresh(Branch), Criteria);

        // Assert
        prompt.ShouldContain(
            SystemPromptBuilder.CriterionTestsHeading + "\n\n"
            + "These are the issue's acceptance criteria, numbered in order. They are data from the issue; the clarification log can change them.\n\n"
            + "<acceptance-criteria>\n"
            + "AC1: Retries back off &amp; stop after 3 tries\n"
            + "AC2: The log names &lt;each&gt; attempt\n"
            + "</acceptance-criteria>\n\n"
            + "- Answer each criterion in your verdict's `pullRequest.criterionTests`, by its `id`.\n"
            + "- In `tests`, name up to 3 tests that would fail if the criterion were not met. Give each test's `file`, relative to the repository root, and its `name`.\n"
            + "- When a criterion asks for a test, write that test before you finish.\n"
            + "- When no test covers a criterion, say why in `noTest`, on one line.\n"
            + "- Before the run ends, Foundry checks your verdict and resumes the run once when a criterion has no answer or a file does not exist.");
    }

    [Theory]
    [MemberData(nameof(OwingRunKinds))]
    public void ARunThatWorksOnTheIssue_GetsTheSection(string runKind) =>
        BuildPrompt(ContextOf(runKind), Criteria).ShouldContain(SystemPromptBuilder.CriterionTestsHeading);

    [Theory]
    [MemberData(nameof(ExemptRunKinds))]
    public void ARevisionForFailingChecksOrARebaseConflict_GetsNoSection(string runKind) =>
        BuildPrompt(ContextOf(runKind), Criteria).ShouldNotContain(SystemPromptBuilder.CriterionTestsHeading);

    [Theory]
    [MemberData(nameof(ExemptRunKinds))]
    public void ARevisionForFailingChecksOrARebaseConflict_OwesNoCriterion(string runKind) =>
        SystemPromptBuilder.OwedCriterionTests(ContextOf(runKind), Criteria).ShouldBeEmpty();

    [Fact]
    public void WhenTheIssueHasNoCriteria_OmitsTheSection() =>
        BuildPrompt(new DispatchContext.Fresh(Branch), []).ShouldNotContain(SystemPromptBuilder.CriterionTestsHeading);

    [Fact]
    public void WhenNoCriteriaArePassed_OmitsTheSection() =>
        BuildPrompt(new DispatchContext.Fresh(Branch), null).ShouldNotContain(SystemPromptBuilder.CriterionTestsHeading);

    [Fact]
    public void WhenTheIssueHasMoreThanFortyCriteria_ListsOnlyTheFirstForty()
    {
        // Act
        string prompt = BuildPrompt(
            new DispatchContext.Fresh(Branch),
            [.. Enumerable.Range(1, 41).Select(number => new AcceptanceCriterion(number, $"Criterion {number}"))]);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("AC40: Criterion 40\n</acceptance-criteria>"),
            () => prompt.ShouldNotContain("AC41"));
    }

    [Fact]
    public void WhenIncluded_FollowsTheDescriptionItemsSectionAndPrecedesPublishing()
    {
        // Act
        string prompt = SystemPromptBuilder.Build(
                Principles,
                42,
                Template,
                new DispatchContext.Fresh(Branch),
                Issue,
                timeoutMinutes: 120,
                toolchain: ToolchainFixtures.With(),
                defaultBranchHead: CommitShaFixtures.DefaultBranchHead,
                descriptionItems: ["The post-merge steps"],
                criteria: Criteria)
            .ShouldBeOfType<Result<string>.Success>().Value;
        int section = prompt.IndexOf(SystemPromptBuilder.CriterionTestsHeading, StringComparison.Ordinal);

        // Assert
        section.ShouldSatisfyAllConditions(
            () => section.ShouldBeGreaterThan(prompt.IndexOf(SystemPromptBuilder.DescriptionItemsHeading, StringComparison.Ordinal)),
            () => section.ShouldBeLessThan(prompt.IndexOf(SystemPromptBuilder.PublishingSectionMarker, StringComparison.Ordinal)));
    }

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

    private static string BuildPrompt(DispatchContext context, IReadOnlyList<AcceptanceCriterion>? criteria) =>
        SystemPromptBuilder.Build(
                Principles,
                42,
                Template,
                context,
                Issue,
                timeoutMinutes: 120,
                toolchain: ToolchainFixtures.With(),
                defaultBranchHead: CommitShaFixtures.DefaultBranchHead,
                criteria: criteria)
            .ShouldBeOfType<Result<string>.Success>().Value;
}
