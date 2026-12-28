using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publishing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publishing.PullRequestTextTests;

public sealed class MissingScreenshots
{
    private const string MissingLine = "> - Screenshots were required but none were attached.";

    private static Screenshot.Attached Attached(string file) =>
        new(ScreenshotFile.TryCreate(file)!, ScreenshotCaption.TryCreate("After the change")!, ScreenshotUrl.TryCreate("https://github.com/user-attachments/assets/1")!);

    private static Screenshot.NotAttached NotAttached(string file) =>
        new(ScreenshotFile.TryCreate(file)!, ScreenshotCaption.TryCreate("Before the change")!, ScreenshotUploadError.Forbidden);

    [Fact]
    public void ARequiredRunThatListedNoScreenshots_WarnsInThePullRequestBody()
    {
        // Act
        PullRequestText text = PullRequestText.Build(
            PullRequestKind.Feature,
            null,
            Descriptions.Create(),
            "Demo",
            42,
            [],
            [],
            [],
            screenshots: [],
            screenshotRequirement: ScreenshotRequirement.Required);

        // Assert
        text.Body.ShouldStartWith("> [!WARNING]\n" + MissingLine + "\n\n");
    }

    [Fact]
    public void ARequiredRunThatListedNoScreenshots_WarnsAfterTheNotAttachedLinesAndBeforeTheAttentionLines()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Descriptions.Create(attention: ["The page needs a sign-in the container lacks."]),
            [],
            [new RevertedFile("assets/demo.mp4", RevertedFileReason.Oversized, 50_540_134)],
            [],
            screenshots: [],
            screenshotRequirement: ScreenshotRequirement.Required);

        // Assert
        comment.ShouldStartWith("""
            > [!WARNING]
            > - 1 file was reverted by Foundry's diff gate and is missing from this change.
            > - Screenshots were required but none were attached.
            > - The page needs a sign-in the container lacks.
            """ + "\n\n");
    }

    [Fact]
    public void ARequiredRunWhoseListedScreenshotFailedToUpload_WarnsOnlyForThatFile()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Descriptions.Create(),
            [],
            [],
            [],
            screenshots: [NotAttached("before.png")],
            screenshotRequirement: ScreenshotRequirement.Required);

        // Assert
        comment.ShouldSatisfyAllConditions(
            () => comment.ShouldContain("> - Screenshot `before.png` was not attached: forbidden"),
            () => comment.ShouldNotContain(MissingLine));
    }

    [Fact]
    public void ARequiredRunThatAttachedScreenshots_DoesNotWarn()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Descriptions.Create(),
            [],
            [],
            [],
            screenshots: [Attached("after.png")],
            screenshotRequirement: ScreenshotRequirement.Required);

        // Assert
        comment.ShouldNotContain("[!WARNING]");
    }

    [Fact]
    public void ARunThatOwedNoScreenshotsAndListedNone_DoesNotWarn()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Descriptions.Create(),
            [],
            [],
            [],
            screenshots: [],
            screenshotRequirement: ScreenshotRequirement.None);

        // Assert
        comment.ShouldNotContain("[!WARNING]");
    }

    [Fact]
    public void ARunThatOwedNoScreenshotsButListedSome_ShowsThemWithoutAWarning()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Descriptions.Create(),
            [],
            [],
            [],
            screenshots: [Attached("after.png")],
            screenshotRequirement: ScreenshotRequirement.None);

        // Assert
        comment.ShouldSatisfyAllConditions(
            () => comment.ShouldContain("![after.png](https://github.com/user-attachments/assets/1)"),
            () => comment.ShouldNotContain("[!WARNING]"));
    }

    [Fact]
    public void ARequiredRunThatListedNoScreenshotsButSaidWhy_ShowsTheReasonInsteadOfTheMissingLine()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Descriptions.Create(
                attention: ["Check the banner."],
                screenshotsSkipped: "Chromium failed to start: <libnss3> is missing, ask @ops"),
            [],
            [],
            [],
            screenshots: [],
            screenshotRequirement: ScreenshotRequirement.Required);

        // Assert
        comment.ShouldStartWith(
            "> [!WARNING]\n"
            + "> - Screenshots were not taken: Chromium failed to start: &lt;libnss3&gt; is missing, ask @\u200Bops\n"
            + "> - Check the banner.\n\n");
    }

    [Fact]
    public void ARequiredRunThatAttachedScreenshotsAndGaveAReason_ShowsNoReason()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Descriptions.Create(screenshotsSkipped: "No rendered UI changed."),
            [],
            [],
            [],
            screenshots: [Attached("after.png")],
            screenshotRequirement: ScreenshotRequirement.Required);

        // Assert
        comment.ShouldNotContain("[!WARNING]");
    }

    [Fact]
    public void ARunThatOwedNoScreenshotsAndGaveAReason_ShowsNoReason()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Descriptions.Create(screenshotsSkipped: "No rendered UI changed."),
            [],
            [],
            [],
            screenshots: [],
            screenshotRequirement: ScreenshotRequirement.None);

        // Assert
        comment.ShouldNotContain("[!WARNING]");
    }
}
