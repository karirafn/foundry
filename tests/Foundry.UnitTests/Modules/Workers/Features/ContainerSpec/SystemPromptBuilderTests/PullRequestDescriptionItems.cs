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

public sealed class PullRequestDescriptionItems
{
    private const string Principles = "Engineering principles.";
    private const string Template = "You are implementing issue #{issueNumber}.\n\n{issueContent}";
    private const string Branch = "feat/42-add-retry";
    private static readonly IssueContent Issue = new("Add retry", "Retry webhook delivery.", [], SpecHashFixtures.Any);

    [Fact]
    public void WhenTheClaimListsItems_ListsThemByIdInOrderAsEncodedData()
    {
        // Act
        string prompt = BuildPrompt(["The commands run against a live model & their outcome", "The post-merge steps <in Notes>"]);

        // Assert
        prompt.ShouldContain(
            "<description-items>\n"
            + "D1: The commands run against a live model &amp; their outcome\n"
            + "D2: The post-merge steps &lt;in Notes&gt;\n"
            + "</description-items>");
    }

    [Fact]
    public void WhenTheClaimListsItems_TellsTheRunHowToAnswerThem()
    {
        // Act
        string prompt = BuildPrompt(["The post-merge steps"]);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain(SystemPromptBuilder.DescriptionItemsHeading + "\n\n"),
            () => prompt.ShouldContain("`pullRequest.descriptionItems`, with its `id` and a Markdown `text` of at most 600 characters."),
            () => prompt.ShouldContain("When something an item asks for could not be done, say so plainly in its answer, and say why."),
            () => prompt.ShouldContain("Foundry checks your verdict and resumes the run once when an item has no answer."));
    }

    [Fact]
    public void WhenTheClaimListsNoItems_OmitsTheSection() =>
        BuildPrompt([]).ShouldNotContain(SystemPromptBuilder.DescriptionItemsHeading);

    [Fact]
    public void WhenNoItemsArePassed_OmitsTheSection() =>
        BuildPrompt(null).ShouldNotContain(SystemPromptBuilder.DescriptionItemsHeading);

    [Fact]
    public void WhenIncluded_FollowsTheScreenshotsSectionAndPrecedesPublishing()
    {
        // Act
        string prompt = SystemPromptBuilder.Build(
                Principles,
                42,
                Template,
                new DispatchContext.Fresh(Branch),
                Issue,
                timeoutMinutes: 120,
                toolchain: ToolchainFixtures.With(chromium: true, playwrightCore: true),
                defaultBranchHead: CommitShaFixtures.DefaultBranchHead,
                screenshots: ScreenshotRequirement.Required,
                descriptionItems: ["The post-merge steps"])
            .ShouldBeOfType<Result<string>.Success>().Value;
        int section = prompt.IndexOf(SystemPromptBuilder.DescriptionItemsHeading, StringComparison.Ordinal);

        // Assert
        section.ShouldSatisfyAllConditions(
            () => section.ShouldBeGreaterThan(prompt.IndexOf(SystemPromptBuilder.PullRequestScreenshotsSectionMarker, StringComparison.Ordinal)),
            () => section.ShouldBeLessThan(prompt.IndexOf(SystemPromptBuilder.PublishingSectionMarker, StringComparison.Ordinal)));
    }

    private static string BuildPrompt(IReadOnlyList<string>? descriptionItems) =>
        SystemPromptBuilder.Build(
                Principles,
                42,
                Template,
                new DispatchContext.Fresh(Branch),
                Issue,
                timeoutMinutes: 120,
                toolchain: ToolchainFixtures.With(),
                defaultBranchHead: CommitShaFixtures.DefaultBranchHead,
                descriptionItems: descriptionItems)
            .ShouldBeOfType<Result<string>.Success>().Value;
}
