using Foundry.Modules.Workers.Features.ContainerSpec;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.ContainerSpec.SystemPromptBuilderTests;

public sealed class DescribeSections
{
    [Fact]
    public void WhenDescribed_ListsEverySectionInAssemblyOrderWithItsCondition()
    {
        // Act
        IReadOnlyList<PromptSectionDescriptor> sections = SystemPromptBuilder.DescribeSections(timeoutMinutes: 120);

        // Assert
        sections.Select(section => (section.Key, section.Condition)).ShouldBe(
        [
            ("safety-preamble", PromptSectionCondition.Always),
            ("principles", PromptSectionCondition.Always),
            ("decisions", PromptSectionCondition.Always),
            ("role-prompt", PromptSectionCondition.Always),
            ("issue-content", PromptSectionCondition.Always),
            ("task-list", PromptSectionCondition.Always),
            ("csharp-lsp", PromptSectionCondition.DotnetImage),
            ("rendering-ui-changes", PromptSectionCondition.BrowserRenderingImage),
            ("pull-request-screenshots", PromptSectionCondition.ScreenshotsRequired),
            ("pull-request-description-items", PromptSectionCondition.DescriptionItemsListed),
            ("criterion-tests", PromptSectionCondition.CriteriaListed),
            ("checks-script", PromptSectionCondition.ChecksRunByFoundry),
            ("pre-pr", PromptSectionCondition.DockerImage),
            ("publishing", PromptSectionCondition.Always),
            ("fresh", PromptSectionCondition.Fresh),
            ("continuation", PromptSectionCondition.Continuation),
            ("review-feedback", PromptSectionCondition.Revision),
            ("review-findings", PromptSectionCondition.Revision),
            ("failing-checks", PromptSectionCondition.Revision),
            ("rebase-conflict", PromptSectionCondition.RebaseConflict),
            ("input-provided", PromptSectionCondition.Revision),
            ("spec-changed", PromptSectionCondition.Revision),
            ("clarifications", PromptSectionCondition.Clarifications),
        ]);
    }

    [Fact]
    public void WhenDescribed_ThePublishingSectionShowsTheTimeoutFromSettings()
    {
        // Act
        PromptSectionDescriptor publishing = SystemPromptBuilder.DescribeSections(timeoutMinutes: 75)
            .Single(section => section.Key == "publishing");

        // Assert
        publishing.Content.ShouldSatisfyAllConditions(
            () => publishing.Content.ShouldStartWith(SystemPromptBuilder.PublishingSectionMarker),
            () => publishing.Content.ShouldContain("roughly 75 minutes of wall-clock budget"));
    }

    [Fact]
    public void WhenDescribed_RunSpecificValuesAreLeftAsPlaceholders()
    {
        // Act
        IReadOnlyList<PromptSectionDescriptor> sections = SystemPromptBuilder.DescribeSections(timeoutMinutes: 120);

        // Assert
        sections.ShouldSatisfyAllConditions(
            () => sections.Single(s => s.Key == "fresh").Content.ShouldContain("<branch-name>{branchName}</branch-name>"),
            () => sections.Single(s => s.Key == "issue-content").Content.ShouldContain("<issue-title>{issueTitle}</issue-title>"),
            () => sections.Single(s => s.Key == "issue-content").Content.ShouldContain("<issue-body>\n{issueBody}\n</issue-body>"),
            () => sections.Single(s => s.Key == "issue-content").Content.ShouldContain("{issueComment}"),
            () => sections.Single(s => s.Key == "issue-content").Content.ShouldNotContain("{issueApiUrl}"),
            () => sections.Single(s => s.Key == "review-feedback").Content.ShouldContain("- {reviewComment}"),
            () => sections.Single(s => s.Key == "failing-checks").Content.ShouldContain("- {checkName} ({conclusion}) {detailsUrl}"),
            () => sections.Single(s => s.Key == "pull-request-description-items").Content.ShouldContain("D1: {descriptionItem}"),
            () => sections.Single(s => s.Key == "criterion-tests").Content.ShouldContain("AC1: {acceptanceCriterion}"),
            () => sections.Single(s => s.Key == "checks-script").Content.ShouldStartWith(SystemPromptBuilder.ChecksScriptSectionMarker),
            () => sections.Single(s => s.Key == "rebase-conflict").Content.ShouldStartWith(SystemPromptBuilder.RebaseConflictSectionMarker),
            () => sections.Single(s => s.Key == "role-prompt").Content.ShouldBe(SystemPromptBuilder.RolePromptSlot),
            () => sections.Single(s => s.Key == "decisions").Content.ShouldBe(SystemPromptBuilder.DecisionsSlot));
    }

    [Fact]
    public void WhenDescribed_TheIssueContentSectionShowsTheTrackerContextWithPlaceholders()
    {
        // Act
        PromptSectionDescriptor issueContent = SystemPromptBuilder.DescribeSections(timeoutMinutes: 120)
            .Single(section => section.Key == "issue-content");

        // Assert
        issueContent.ShouldSatisfyAllConditions(
            () => issueContent.Title.ShouldBe(
                "Issue content and Tracker Context read by Foundry at dispatch (fills {issueContent})"),
            () => issueContent.Content.ShouldContain(
                "<referenced-issue number=\"{referencedIssueNumber}\" relation=\"{relation}\" "
                + "state=\"{state}\" closing-merge-request=\"{closingMergeRequest}\" labels=\"{labels}\">"),
            () => issueContent.Content.ShouldContain("<title>{referencedIssueTitle}</title>"),
            () => issueContent.Content.ShouldContain("<body>\n{referencedIssueBody}\n</body>"),
            () => issueContent.Content.ShouldContain("<open-issue number=\"{openIssueNumber}\">{openIssueTitle}</open-issue>"),
            () => issueContent.Content.IndexOf("</issue-content>", StringComparison.Ordinal)
                .ShouldBeLessThan(issueContent.Content.IndexOf("<referenced-issues>", StringComparison.Ordinal)));
    }

    [Fact]
    public void WhenDescribed_TheSafetyPreambleIsTheOneEveryPromptStartsWith()
    {
        // Act
        PromptSectionDescriptor preamble = SystemPromptBuilder.DescribeSections(timeoutMinutes: 120)[0];

        // Assert
        preamble.Content.ShouldBe(SystemPromptBuilder.SafetyPreamble);
    }

    [Fact]
    public void WhenDescribed_ThePrinciplesSectionIsASlotForEachRolesOwnPrinciples()
    {
        // Act
        PromptSectionDescriptor principles = SystemPromptBuilder.DescribeSections(timeoutMinutes: 120)
            .Single(section => section.Key == "principles");

        // Assert
        principles.Content.ShouldBe(SystemPromptBuilder.PrinciplesSlot);
    }
}
