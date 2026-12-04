using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher.Publish;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publisher.Publish.PublishOutputParserTests;

// The lines are the ones workers/tests/publisher.bats asserts publisher.sh prints.
public sealed class Screenshots
{
    private const string Sha = "3333333333333333333333333333333333333333";

    private static ScreenshotFile File(string name) => ScreenshotFile.TryCreate(name)!;

    [Fact]
    public void APublishedResult_CarriesEachScreenshotLineInOrder()
    {
        // Arrange
        string log = $"""
            FOUNDRY_RUN_COMMIT {Sha} first
            FOUNDRY_SCREENSHOT file=before.png url=https://github.com/user-attachments/assets/0c1d2e3f-before
            2026-12-04T12:00:00.123Z FOUNDRY_SCREENSHOT file=shot.png url=/uploads/66dbcd21ec5d24ed6ea225176098d52b/shot.png
            FOUNDRY_SCREENSHOT file=big.png error=too_large
            FOUNDRY_SCREENSHOT file=link.png error=invalid
            FOUNDRY_SCREENSHOT file=ghe.png error=unsupported_host
            FOUNDRY_SCREENSHOT file=denied.png error=forbidden
            FOUNDRY_SCREENSHOT file=down.png error=failed
            FOUNDRY_PUBLISH result=published head={Sha} commits=1
            """;

        // Act
        PublishResult result = PublishOutputParser.Parse(0, log);

        // Assert
        result.ShouldBeOfType<PublishResult.Published>().Screenshots.ShouldBe(
        [
            new ScreenshotUpload.Uploaded(File("before.png"), ScreenshotUrl.TryCreate("https://github.com/user-attachments/assets/0c1d2e3f-before")!),
            new ScreenshotUpload.Uploaded(File("shot.png"), ScreenshotUrl.TryCreate("/uploads/66dbcd21ec5d24ed6ea225176098d52b/shot.png")!),
            new ScreenshotUpload.NotUploaded(File("big.png"), ScreenshotUploadError.TooLarge),
            new ScreenshotUpload.NotUploaded(File("link.png"), ScreenshotUploadError.Invalid),
            new ScreenshotUpload.NotUploaded(File("ghe.png"), ScreenshotUploadError.UnsupportedHost),
            new ScreenshotUpload.NotUploaded(File("denied.png"), ScreenshotUploadError.Forbidden),
            new ScreenshotUpload.NotUploaded(File("down.png"), ScreenshotUploadError.Failed),
        ]);
    }

    [Theory]
    [InlineData("http://github.com/user-attachments/assets/1")]
    [InlineData("/-/project/1/uploads/abc/shot.png")]
    [InlineData("javascript:alert(1)")]
    public void AUrlTheProviderCouldNotHaveServed_CountsAsFailed(string url)
    {
        // Arrange
        string log = $"""
            FOUNDRY_SCREENSHOT file=after.png url={url}
            FOUNDRY_PUBLISH result=published head={Sha} commits=1
            """;

        // Act
        PublishResult result = PublishOutputParser.Parse(0, log);

        // Assert
        result.ShouldBeOfType<PublishResult.Published>().Screenshots
            .ShouldBe([new ScreenshotUpload.NotUploaded(File("after.png"), ScreenshotUploadError.Failed)]);
    }

    [Fact]
    public void AnUnknownErrorKind_CountsAsFailed()
    {
        // Arrange
        string log = $"""
            FOUNDRY_SCREENSHOT file=after.png error=exploded
            FOUNDRY_PUBLISH result=published head={Sha} commits=1
            """;

        // Act
        PublishResult result = PublishOutputParser.Parse(0, log);

        // Assert
        result.ShouldBeOfType<PublishResult.Published>().Screenshots
            .ShouldBe([new ScreenshotUpload.NotUploaded(File("after.png"), ScreenshotUploadError.Failed)]);
    }

    [Fact]
    public void ALineWithANameOffTheAllowlist_IsSkipped()
    {
        // Arrange
        string log = $"""
            FOUNDRY_SCREENSHOT file=../after.png error=invalid
            FOUNDRY_PUBLISH result=published head={Sha} commits=1
            """;

        // Act
        PublishResult result = PublishOutputParser.Parse(0, log);

        // Assert
        result.ShouldBeOfType<PublishResult.Published>().Screenshots.ShouldBeEmpty();
    }

    [Fact]
    public void APublishedResultWithNoScreenshotLine_CarriesNone()
    {
        // Act
        PublishResult result = PublishOutputParser.Parse(0, $"FOUNDRY_PUBLISH result=published head={Sha} commits=1");

        // Assert
        result.ShouldBeOfType<PublishResult.Published>().Screenshots.ShouldBeEmpty();
    }
}
