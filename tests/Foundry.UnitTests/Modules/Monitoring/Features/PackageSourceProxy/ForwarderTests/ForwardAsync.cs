using System.Net;
using System.Text;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.PackageSourceProxy;
using Foundry.Modules.Monitoring.Features.PackageSources;
using Foundry.UnitTests.Modules.Monitoring.Features.PackageSources;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.PackageSourceProxy.ForwarderTests;

public sealed class ForwardAsync : IDisposable
{
    private const string Origin = "https://gitlab.com";
    private const string Directory = "/api/v4/groups/42/-/packages/nuget/";
    private const string ServiceIndexUrl = Origin + Directory + "index.json";
    private const string RegistrationUrl = Origin + Directory + "metadata/contoso.common/index.json";
    private const string PageUrl = Origin + Directory + "metadata/contoso.common/page/1.0.0/1.0.0.json";
    private const string PackageId = "Contoso.Common";

    private const string DownloadUrl =
        Origin + "/api/v4/projects/9/packages/nuget/download/Contoso.Common/1.0.0/contoso.common.1.0.0.nupkg";

    private static readonly ProxiedPackageSource GroupFeed = new(
        PackageSourceId.New(),
        new Uri(ServiceIndexUrl),
        new Uri("http://host.docker.internal:5287/package-sources/"));

    private static readonly ProxiedRequest UnderDirectory = new ProxiedRequest.UnderDirectory(new Uri(RegistrationUrl));

    private static readonly ProxiedRequest Download = new ProxiedRequest.GroupFeedDownload(new Uri(DownloadUrl), PackageId);

    private const string ServiceIndex =
        $$"""{"version":"3.0.0","resources":[{"@id":"{{Origin}}{{Directory}}metadata","@type":"RegistrationsBaseUrl"}]}""";

    private readonly FakeUpstream _upstream = new();
    private readonly ManualTimeProvider _time = new();
    private readonly DefaultHttpContext _context = new() { Response = { Body = new MemoryStream() } };

    public void Dispose() => _upstream.Dispose();

    private Task RunAsync(ProxiedRequest request, CancellationToken? cancellationToken = null)
    {
        HttpClient httpClient = new(_upstream);
        ProxyPackageSourceRequest.Forwarder sut = new(
            new PackageSourceUpstreamClient(httpClient),
            _time,
            NullLogger<ProxyPackageSourceRequest.Forwarder>.Instance);
        return sut.ForwardAsync(
            _context.Response,
            GroupFeed,
            new Uri(ServiceIndexUrl),
            UpstreamMethod.Get,
            request,
            credential: null,
            cancellationToken ?? TestContext.Current.CancellationToken);
    }

    private async Task UntilRequestedAsync(int count)
    {
        while (_upstream.Requests.Count < count)
        {
            await Task.Yield();
        }
    }

    private string ResponseBody() => Encoding.UTF8.GetString(((MemoryStream)_context.Response.Body).ToArray());

    private static Func<CancellationToken, Task<HttpResponseMessage>> After(TaskCompletionSource gate, Func<HttpResponseMessage> respond) =>
        async cancellationToken =>
        {
            await gate.Task.WaitAsync(cancellationToken);
            return respond();
        };

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public void TheUpstreamTimeout_IsThirtySeconds() =>
        PackageSourceProxyOptions.UpstreamTimeout.ShouldBe(TimeSpan.FromSeconds(30));

    [Fact]
    public async Task WhenHeadersArriveAfterTwelveSeconds_RelaysTheResponse()
    {
        // Arrange
        TaskCompletionSource headers = new();
        _upstream.Answer(RegistrationUrl, After(headers, () => Json("""{"count":0}""")));
        Task forward = RunAsync(UnderDirectory);
        await UntilRequestedAsync(1);

        // Act
        _time.Advance(TimeSpan.FromSeconds(12));
        headers.SetResult();
        await forward;

        // Assert
        _context.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
        ResponseBody().ShouldBe("""{"count":0}""");
        _upstream.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WhenHeadersNeverArrive_Answers502TimedOutAtTheDeadlineAfterOneRequest()
    {
        // Arrange
        _upstream.Hang(RegistrationUrl);
        Task forward = RunAsync(UnderDirectory);
        await UntilRequestedAsync(1);

        // Act
        _time.Advance(PackageSourceProxyOptions.UpstreamTimeout);
        await forward;

        // Assert
        _context.Response.ShouldSatisfyAllConditions(
            () => _context.Response.StatusCode.ShouldBe(StatusCodes.Status502BadGateway),
            () => _context.Response.ContentType.ShouldBe("text/plain; charset=utf-8"),
            () => ResponseBody().ShouldBe($"The package source {ServiceIndexUrl} timed out.\n"),
            () => _upstream.Requests.Count.ShouldBe(1));
    }

    [Fact]
    public async Task WhenTheWorkerDisconnects_TheCancellationIsNotAnswered()
    {
        // Arrange
        using CancellationTokenSource requestAborted = new();
        _upstream.Hang(RegistrationUrl);
        Task forward = RunAsync(UnderDirectory, requestAborted.Token);
        await UntilRequestedAsync(1);

        // Act
        await requestAborted.CancelAsync();

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(forward);
        ResponseBody().ShouldBeEmpty();
    }

    [Fact]
    public async Task TheConfirmationsServiceIndexRegistrationAndPageReads_ShareOneDeadline()
    {
        // Arrange
        TaskCompletionSource index = new();
        TaskCompletionSource registration = new();
        _upstream
            .Answer(ServiceIndexUrl, After(index, () => Json(ServiceIndex)))
            .Answer(RegistrationUrl, After(registration, () => Json($$"""{"count":1,"items":[{"@id":"{{PageUrl}}","count":1}]}""")))
            .Hang(PageUrl);
        Task forward = RunAsync(Download);

        // Act
        await UntilRequestedAsync(1);
        _time.Advance(TimeSpan.FromSeconds(10));
        index.SetResult();
        await UntilRequestedAsync(2);
        _time.Advance(TimeSpan.FromSeconds(10));
        registration.SetResult();
        await UntilRequestedAsync(3);
        _time.Advance(TimeSpan.FromSeconds(10));
        await forward;

        // Assert
        _context.Response.StatusCode.ShouldBe(StatusCodes.Status502BadGateway);
        ResponseBody().ShouldBe($"The package source {ServiceIndexUrl} timed out.\n");
        _upstream.Requests.Select(r => r.Url.AbsoluteUri).ShouldBe([ServiceIndexUrl, RegistrationUrl, PageUrl]);
    }

    [Fact]
    public async Task WhenTheConnectionDropsWhileReadingTheRegistration_Answers502()
    {
        // Arrange
        _upstream
            .Json(ServiceIndexUrl, ServiceIndex)
            .Answer(RegistrationUrl, _ => Task.FromResult(UpstreamBodies.Ok(new DroppingStream(), "application/json")));

        // Act
        await RunAsync(Download);

        // Assert
        _context.Response.StatusCode.ShouldBe(StatusCodes.Status502BadGateway);
        ResponseBody().ShouldBe(
            $"Foundry could not read the package source {ServiceIndexUrl} to confirm a download of {PackageId}.\n");
    }

    [Fact]
    public async Task WhenTheConnectionDropsWhileReadingARelayedJsonBody_Answers502CouldNotReach()
    {
        // Arrange
        _upstream.Answer(RegistrationUrl, _ => Task.FromResult(UpstreamBodies.Ok(new DroppingStream(), "application/json")));

        // Act
        await RunAsync(UnderDirectory);

        // Assert
        _context.Response.StatusCode.ShouldBe(StatusCodes.Status502BadGateway);
        ResponseBody().ShouldBe($"Foundry could not reach the package source {ServiceIndexUrl}.\n");
    }

    [Fact]
    public async Task WhenAPackageKeepsStreamingPastTheDeadline_DeliversItInFull()
    {
        // Arrange
        byte[] head = [1, 2, 3];
        byte[] tail = [4, 5, 6, 7];
        GatedStream body = new(head, tail);
        _upstream
            .Json(ServiceIndexUrl, ServiceIndex)
            .Json(RegistrationUrl, $$"""{"items":[{"items":[{"packageContent":"{{DownloadUrl}}"}]}]}""")
            .Answer(DownloadUrl, _ => Task.FromResult(UpstreamBodies.Ok(body, "application/octet-stream")));
        Task forward = RunAsync(Download);
        while (_context.Response.Body.Length < head.Length)
        {
            await Task.Yield();
        }

        // Act
        _time.Advance(PackageSourceProxyOptions.UpstreamTimeout + TimeSpan.FromSeconds(1));
        body.Release();
        await forward;

        // Assert
        _context.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
        ((MemoryStream)_context.Response.Body).ToArray().ShouldBe([1, 2, 3, 4, 5, 6, 7]);
    }

    [Fact]
    public async Task WhenTheUpstreamAnswers500_PassesItThroughAfterOneRequest()
    {
        // Arrange
        _upstream.Status(RegistrationUrl, HttpStatusCode.InternalServerError);

        // Act
        await RunAsync(UnderDirectory);

        // Assert
        _context.Response.StatusCode.ShouldBe(StatusCodes.Status500InternalServerError);
        _upstream.Requests.Count.ShouldBe(1);
    }
}
