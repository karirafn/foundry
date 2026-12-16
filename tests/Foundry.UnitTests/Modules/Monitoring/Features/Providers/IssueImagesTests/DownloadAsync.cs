using System.Net;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.Providers.IssueImages;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Providers.IssueImagesTests;

public sealed class DownloadAsync
{
    private const string Link = "https://github.com/user-attachments/assets/1f2e";
    private const string Storage = "https://storage.example.com/blob/1f2e";
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47];
    private static readonly IssueImageCredential Credential = new("Authorization", "Bearer account-token");

    private static Task<IssueImageDownload> ActAsync(ImageHostHandler handler, string url = Link) =>
        new IssueImageDownloader(new HttpClient(handler))
            .DownloadAsync(Link, new IssueImageRequest(new Uri(url), Credential), TestContext.Current.CancellationToken);

    [Fact]
    public async Task WhenTheHostServesAPng_ReturnsItsBytesAsPng()
    {
        // Arrange
        ImageHostHandler handler = new ImageHostHandler().Serve(Link, "image/png", Png);

        // Act
        IssueImageDownload result = await ActAsync(handler);

        // Assert
        IssueImageDownload.Downloaded downloaded = result.ShouldBeOfType<IssueImageDownload.Downloaded>();
        downloaded.ShouldSatisfyAllConditions(
            () => downloaded.Format.ShouldBe(IssueImageFormat.Png),
            () => downloaded.Content.ToArray().ShouldBe(Png),
            () => downloaded.Link.ShouldBe(Link));
    }

    [Fact]
    public async Task SendsTheCredentialToTheHostTheProviderNamed()
    {
        // Arrange
        ImageHostHandler handler = new ImageHostHandler().Serve(Link, "image/png", Png);

        // Act
        await ActAsync(handler);

        // Assert
        handler.Requests.ShouldHaveSingleItem().Headers.Authorization.ShouldNotBeNull().Parameter.ShouldBe("account-token");
    }

    [Fact]
    public async Task WhenRedirectedToAnotherHost_FollowsWithoutTheCredential()
    {
        // Arrange
        ImageHostHandler handler = new ImageHostHandler()
            .Redirect(Link, Storage)
            .Serve(Storage, "image/jpeg", Png);

        // Act
        IssueImageDownload result = await ActAsync(handler);

        // Assert
        result.ShouldBeOfType<IssueImageDownload.Downloaded>().Format.ShouldBe(IssueImageFormat.Jpeg);
        handler.Requests[1].Headers.Authorization.ShouldBeNull();
    }

    [Fact]
    public async Task WhenRedirectedOnTheSameHost_KeepsTheCredential()
    {
        // Arrange
        const string moved = "https://github.com/user-attachments/files/1f2e";
        ImageHostHandler handler = new ImageHostHandler()
            .Redirect(Link, moved)
            .Serve(moved, "image/png", Png);

        // Act
        await ActAsync(handler);

        // Assert
        handler.Requests[1].Headers.Authorization.ShouldNotBeNull().Parameter.ShouldBe("account-token");
    }

    [Fact]
    public async Task WhenTheHostAnswersNotFound_FailsNamingTheStatus()
    {
        // Arrange
        ImageHostHandler handler = new ImageHostHandler().Answer(Link, HttpStatusCode.NotFound);

        // Act
        IssueImageDownload result = await ActAsync(handler);

        // Assert
        result.ShouldBeOfType<IssueImageDownload.Failed>().Reason.ShouldBe("the provider answered HTTP 404");
    }

    [Fact]
    public async Task WhenTheContentIsNotAnImage_FailsNamingTheContentType()
    {
        // Arrange
        ImageHostHandler handler = new ImageHostHandler().Serve(Link, "text/html", "<html/>"u8.ToArray());

        // Act
        IssueImageDownload result = await ActAsync(handler);

        // Assert
        result.ShouldBeOfType<IssueImageDownload.Failed>().Reason
            .ShouldBe("not a png, jpeg, gif or webp image (content type text/html)");
    }

    [Fact]
    public async Task WhenTheBodyExceedsTenMegabytes_FailsAsTooLarge()
    {
        // Arrange
        ImageHostHandler handler = new ImageHostHandler()
            .Serve(Link, "image/png", new byte[IssueImageDownloader.MaxImageBytes + 1]);

        // Act
        IssueImageDownload result = await ActAsync(handler);

        // Assert
        result.ShouldBeOfType<IssueImageDownload.Failed>().Reason.ShouldBe("larger than 10 MB");
    }

    [Fact]
    public async Task WhenTheBodyIsExactlyTenMegabytes_ReturnsIt()
    {
        // Arrange
        ImageHostHandler handler = new ImageHostHandler()
            .Serve(Link, "image/gif", new byte[IssueImageDownloader.MaxImageBytes]);

        // Act
        IssueImageDownload result = await ActAsync(handler);

        // Assert
        result.ShouldBeOfType<IssueImageDownload.Downloaded>().Content.Length.ShouldBe((int)IssueImageDownloader.MaxImageBytes);
    }

    [Fact]
    public async Task WhenTheRequestTimesOut_FailsWithoutThrowing()
    {
        // Arrange
        ImageHostHandler handler = new ImageHostHandler().Throw(Link, new TaskCanceledException("timed out"));

        // Act
        IssueImageDownload result = await ActAsync(handler);

        // Assert
        result.ShouldBeOfType<IssueImageDownload.Failed>().Reason.ShouldBe("no answer within 30 seconds");
    }

    [Fact]
    public async Task WhenTheConnectionFails_FailsWithoutThrowing()
    {
        // Arrange
        ImageHostHandler handler = new ImageHostHandler()
            .Throw(Link, new HttpRequestException(HttpRequestError.ConnectionError, "refused"));

        // Act
        IssueImageDownload result = await ActAsync(handler);

        // Assert
        result.ShouldBeOfType<IssueImageDownload.Failed>().Reason.ShouldBe("the request failed (ConnectionError)");
    }
}
