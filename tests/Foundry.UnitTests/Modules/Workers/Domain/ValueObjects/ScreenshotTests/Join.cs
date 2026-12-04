using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.ScreenshotTests;

public sealed class Join
{
    private static ScreenshotFile File(string name) => ScreenshotFile.TryCreate(name)!;

    private static ScreenshotCaption Caption(string text) => ScreenshotCaption.TryCreate(text)!;

    private static readonly ScreenshotUrl Url = ScreenshotUrl.TryCreate("https://github.com/user-attachments/assets/1")!;

    [Fact]
    public void EachListedScreenshot_TakesItsUploadsResultInTheVerdictsOrder()
    {
        // Arrange
        ListedScreenshot[] listed =
        [
            new(File("before.png"), Caption("Before")),
            new(File("after.png"), Caption("After")),
        ];
        ScreenshotUpload[] uploads =
        [
            new ScreenshotUpload.Uploaded(File("after.png"), Url),
            new ScreenshotUpload.NotUploaded(File("before.png"), ScreenshotUploadError.Forbidden),
        ];

        // Act
        IReadOnlyList<Screenshot> set = Screenshot.Join(listed, uploads);

        // Assert
        set.ShouldBe(
        [
            new Screenshot.NotAttached(File("before.png"), Caption("Before"), ScreenshotUploadError.Forbidden),
            new Screenshot.Attached(File("after.png"), Caption("After"), Url),
        ]);
    }

    [Fact]
    public void AListedScreenshotWithNoUploadLine_IsNotAttachedAsFailed()
    {
        // Act
        IReadOnlyList<Screenshot> set = Screenshot.Join([new(File("after.png"), Caption("After"))], []);

        // Assert
        set.ShouldBe([new Screenshot.NotAttached(File("after.png"), Caption("After"), ScreenshotUploadError.Failed)]);
    }

    [Fact]
    public void AnUploadForANameTheVerdictDoesNotList_IsDropped()
    {
        // Act
        IReadOnlyList<Screenshot> set = Screenshot.Join([], [new ScreenshotUpload.Uploaded(File("stray.png"), Url)]);

        // Assert
        set.ShouldBeEmpty();
    }
}
