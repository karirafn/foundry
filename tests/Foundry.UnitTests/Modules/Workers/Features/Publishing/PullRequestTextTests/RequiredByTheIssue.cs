using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publishing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publishing.PullRequestTextTests;

public sealed class RequiredByTheIssue
{
    private static readonly string[] Items = ["The commands run against a live model", "The post-merge steps"];

    private static Screenshot.Attached Attached(string file) =>
        new(ScreenshotFile.TryCreate(file)!, ScreenshotCaption.TryCreate("After the change")!, ScreenshotUrl.TryCreate("https://github.com/user-attachments/assets/1")!);

    private static string Body(PullRequestDescription? description, IReadOnlyList<string>? items, IReadOnlyList<Screenshot>? screenshots = null) =>
        PullRequestText.Build(
            PullRequestKind.Feature,
            null,
            description,
            "Demo",
            42,
            ["Add retry"],
            [],
            [],
            screenshots: screenshots,
            descriptionItems: items).Body;

    [Fact]
    public void AnsweredItems_FollowVerifiedInIdOrderAndPrecedeTheScreenshots()
    {
        // Act
        string body = Body(
            Descriptions.Create(
                notes: "Notes.",
                descriptionItems: [("D2", "1. Run `make migrate`.\n2. Restart."), ("D1", "Ran `claude -p`: it passed.")]),
            Items,
            [Attached("after.png")]);

        // Assert
        body.ShouldContain(
            "**Verified**\n- dotnet test: 12 passed.\n\n"
            + "**Required by the issue**\n\n"
            + "**The commands run against a live model**\n\nRan `claude -p`: it passed.\n\n"
            + "**The post-merge steps**\n\n1. Run `make migrate`.\n2. Restart.\n\n"
            + "**Screenshots**");
    }

    [Fact]
    public void AnAnswerToAnIdBeyondTheListedItems_IsLeftOut()
    {
        // Act
        string body = Body(Descriptions.Create(descriptionItems: [("D1", "Ran it."), ("D3", "Unlisted.")]), Items);

        // Assert
        body.ShouldSatisfyAllConditions(
            () => body.ShouldContain("**The commands run against a live model**\n\nRan it."),
            () => body.ShouldNotContain("Unlisted."));
    }

    [Fact]
    public void ModelTextInAnItemOrAnswer_IsNeutralized()
    {
        // Act
        string body = Body(Descriptions.Create(descriptionItems: [("D1", "Pinged @octocat <b>here</b>.")]), ["Ask @octocat <i>first</i>"]);

        // Assert
        body.ShouldSatisfyAllConditions(
            () => body.ShouldContain("**Ask @​octocat &lt;i&gt;first&lt;/i&gt;**"),
            () => body.ShouldContain("Pinged @​octocat &lt;b&gt;here&lt;/b&gt;."));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithNoAnswerForAListedItem_TheSectionIsLeftOut(bool itemsListed)
    {
        // Act
        string body = Body(Descriptions.Create(descriptionItems: [("D1", "Ran it.")]), itemsListed ? [] : null);

        // Assert
        body.ShouldNotContain(PullRequestText.RequiredByTheIssueLabel);
    }

    [Fact]
    public void AnUnansweredItem_IsNamedInTheAlertAfterTheScreenshotLineAndBeforeTheAttentionItems()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Descriptions.Create(attention: ["Check staging."], descriptionItems: [("D2", "Listed in Notes.")]),
            [],
            [],
            [],
            screenshots: [],
            screenshotRequirement: ScreenshotRequirement.Required,
            descriptionItems: Items);

        // Assert
        comment.ShouldStartWith("""
            > [!WARNING]
            > - Screenshots were required but none were attached.
            > - Not recorded: The commands run against a live model
            > - Check staging.
            """ + "\n\n");
    }

    [Fact]
    public void WithNoDescription_EveryListedItemIsNamedInTheAlert()
    {
        // Act
        string body = Body(null, Items);

        // Assert
        body.ShouldStartWith("""
            > [!WARNING]
            > - Not recorded: The commands run against a live model
            > - Not recorded: The post-merge steps
            """ + "\n\n");
    }

    [Fact]
    public void WhenEveryListedItemIsAnswered_TheAlertNamesNone()
    {
        // Act
        string body = Body(Descriptions.Create(descriptionItems: [("D1", "Ran it."), ("D2", "In Notes.")]), Items);

        // Assert
        body.ShouldNotContain(PullRequestText.NotRecordedPrefix);
    }

    [Fact]
    public void ASummaryComment_ShowsTheAnswersToo()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Descriptions.Create(descriptionItems: [("D1", "Ran it.")]),
            [],
            [],
            [],
            descriptionItems: ["The commands run against a live model"]);

        // Assert
        comment.ShouldContain("**Required by the issue**\n\n**The commands run against a live model**\n\nRan it.");
    }
}
