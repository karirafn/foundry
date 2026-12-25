using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Shared.Infrastructure.Docker;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.ContainerSpec;

public sealed class IssueImagesTests
{
    [Fact]
    public void LinksIn_FindsMarkdownAndHtmlImagesOnceEachInOrder()
    {
        // Arrange
        ReviewComment[] comments =
        [
            new("First ![a](https://h/1.png \"title\") then <img width=\"300\" alt=\"b\" src=\"https://h/2.png\" />"),
            new("Again ![a](https://h/1.png) and a [link](https://h/3.png) and ![c](</uploads/0123456789abcdef0123456789abcdef/c.png>)"),
        ];

        // Act
        IReadOnlyList<string> links = IssueImages.LinksIn(comments);

        // Assert
        links.ShouldBe(["https://h/1.png", "https://h/2.png", "/uploads/0123456789abcdef0123456789abcdef/c.png"]);
    }

    [Fact]
    public void LinksIn_FindsTheLinksOfPlainTextsOnceEachInTextOrder()
    {
        // Act
        IReadOnlyList<string> links = IssueImages.LinksIn(
            ["Body ![a](https://h/2.png)", "Comment <img src=\"https://h/1.png\"> and ![b](https://h/2.png)"]);

        // Assert
        links.ShouldBe(["https://h/2.png", "https://h/1.png"]);
    }

    [Fact]
    public void From_WritesEachDownloadAtItsPositionWithItsFormatsExtensionOwnedByTheWorker()
    {
        // Arrange
        byte[] jpeg = [0xFF, 0xD8];

        // Act
        IssueImages images = IssueImages.From(
            [
                new IssueImageDownload.Failed("https://h/1.png", "the provider answered HTTP 404"),
                new IssueImageDownload.Downloaded("https://h/2.jpg", IssueImageFormat.Jpeg, jpeg),
            ],
            IssueImages.RevisionDirectory);

        // Assert
        images.Files.Count.ShouldBe(2);
        images.Files[0].ShouldBe(new ContainerFile.Directory("/handoff/in/images", 1000, 1000, 0b111_101_101));
        ContainerFile.Bytes file = images.Files[1].ShouldBeOfType<ContainerFile.Bytes>();
        file.ShouldSatisfyAllConditions(
            () => file.Path.ShouldBe("/handoff/in/images/2.jpg"),
            () => file.Content.ToArray().ShouldBe(jpeg),
            () => file.Uid.ShouldBe(1000),
            () => file.Mode.ShouldBe(0b110_100_100));
    }

    [Fact]
    public void From_WithNothingDownloaded_UploadsNoFiles()
    {
        // Act
        IssueImages images = IssueImages.From(
            [new IssueImageDownload.NotAnUpload("https://h/1.png")],
            IssueImages.RevisionDirectory);

        // Assert
        images.Files.ShouldBeEmpty();
    }

    [Fact]
    public void Unfetched_NamesTheReasonForEveryLink()
    {
        // Act
        string lines = IssueImages.Unfetched(["https://h/1.png"], "no credential covers the repository")
            .LinesFor("![a](https://h/1.png)");

        // Assert
        lines.ShouldBe("\nImage https://h/1.png could not be fetched: no credential covers the repository");
    }
}
