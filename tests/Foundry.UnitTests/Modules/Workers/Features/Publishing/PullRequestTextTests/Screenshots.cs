using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publishing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publishing.PullRequestTextTests;

public sealed class Screenshots
{
    private static readonly PullRequestDescription Description = Descriptions.Create(notes: "No migration.");

    private static Screenshot.Attached Attached(string file, string caption, string url) =>
        new(ScreenshotFile.TryCreate(file)!, ScreenshotCaption.TryCreate(caption)!, ScreenshotUrl.TryCreate(url)!);

    private static Screenshot.NotAttached NotAttached(string file, ScreenshotUploadError error) =>
        new(ScreenshotFile.TryCreate(file)!, ScreenshotCaption.TryCreate("A caption")!, error);

    private static readonly Screenshot[] TwoAttached =
    [
        Attached("before-narrow.png", "Settings page before, 390 px", "https://github.com/user-attachments/assets/0c1d2e3f-0001"),
        Attached("after-narrow.png", "Settings page after, 390 px", "https://github.com/user-attachments/assets/0c1d2e3f-0002"),
    ];

    private const string Section = """
        **Screenshots**

        Settings page before, 390 px

        ![before-narrow.png](https://github.com/user-attachments/assets/0c1d2e3f-0001)

        Settings page after, 390 px

        ![after-narrow.png](https://github.com/user-attachments/assets/0c1d2e3f-0002)
        """;

    [Fact]
    public void AttachedScreenshots_RenderAfterVerifiedAndBeforeTheImplementationNotes()
    {
        // Act
        PullRequestText text = PullRequestText.Build(
            PullRequestKind.Feature, null, Description, "Demo", 42, [], [], [], screenshots: TwoAttached);

        // Assert
        text.Body.ShouldContain($"- dotnet test: 12 passed.\n\n{Section}\n\n<details><summary>Implementation notes</summary>");
    }

    [Fact]
    public void WithoutADescription_TheSectionFollowsTheChangesFromCommitSubjects()
    {
        // Act
        PullRequestText text = PullRequestText.Build(
            PullRequestKind.Feature, null, null, "Demo", 42, ["Add the settings page"], [], [], screenshots: TwoAttached);

        // Assert
        text.Body.ShouldBe($"**Changes**\n- Add the settings page\n\n{Section}\n\nCloses #42");
    }

    [Fact]
    public void TheSummaryComment_ShowsTheRunsScreenshots()
    {
        // Act
        string comment = PullRequestText.SummaryComment(null, Descriptions.Create(), [], [], [], screenshots: TwoAttached);

        // Assert
        comment.ShouldEndWith($"- dotnet test: 12 passed.\n\n{Section}");
    }

    [Fact]
    public void AGitLabUploadPath_RendersAsGiven()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Descriptions.Create(),
            [],
            [],
            [],
            screenshots: [Attached("shot.png", "The dialog", "/uploads/66dbcd21ec5d24ed6ea225176098d52b/shot.png")]);

        // Assert
        comment.ShouldEndWith("The dialog\n\n![shot.png](/uploads/66dbcd21ec5d24ed6ea225176098d52b/shot.png)");
    }

    [Fact]
    public void ACaptionHoldingMarkup_RendersAsInertText()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Descriptions.Create(),
            [],
            [],
            [],
            screenshots: [Attached("after.png", "- see ] and ( with <b>bold</b> for @octocat `tick", "https://github.com/user-attachments/assets/1")]);

        // Assert
        comment.ShouldEndWith(
            "\\- see ] and ( with &lt;b&gt;bold&lt;/b&gt; for @\u200Boctocat `tick\n\n![after.png](https://github.com/user-attachments/assets/1)");
    }

    [Fact]
    public void EachScreenshotNotAttached_AddsAWarningLineAfterTheDiffGateLinesAndBeforeTheAttentionLines()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Descriptions.Create(attention: ["Check staging."]),
            [],
            [new RevertedFile("assets/demo.mp4", RevertedFileReason.Oversized, 50_540_134)],
            [],
            screenshots:
            [
                NotAttached("before.png", ScreenshotUploadError.Forbidden),
                Attached("after.png", "After", "https://github.com/user-attachments/assets/1"),
                NotAttached("wide.png", ScreenshotUploadError.TooLarge),
            ]);

        // Assert
        comment.ShouldStartWith("""
            > [!WARNING]
            > - 1 file was reverted by Foundry's diff gate and is missing from this change.
            > - Screenshot `before.png` was not attached: forbidden
            > - Screenshot `wide.png` was not attached: too_large
            > - Check staging.
            """ + "\n\n");
    }

    [Fact]
    public void ARunWhoseEveryScreenshotFailed_RendersTheWarningsButNoSection()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Descriptions.Create(),
            [],
            [],
            [],
            screenshots: [NotAttached("after.png", ScreenshotUploadError.UnsupportedHost)]);

        // Assert
        comment.ShouldSatisfyAllConditions(
            () => comment.ShouldStartWith("> [!WARNING]\n> - Screenshot `after.png` was not attached: unsupported_host\n\n"),
            () => comment.ShouldNotContain("**Screenshots**"));
    }

    [Fact]
    public void ARunThatAttachedNoScreenshots_RendersNoSectionAndNoWarning()
    {
        // Act
        string comment = PullRequestText.SummaryComment(null, Descriptions.Create(), [], [], [], screenshots: []);

        // Assert
        comment.ShouldSatisfyAllConditions(
            () => comment.ShouldNotContain("Screenshot"),
            () => comment.ShouldNotContain("[!WARNING]"));
    }
}
