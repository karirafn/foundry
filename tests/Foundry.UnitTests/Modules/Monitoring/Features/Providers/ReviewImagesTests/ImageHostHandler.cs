using System.Net;
using System.Net.Http.Headers;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Providers.ReviewImagesTests;

/// <summary>Answers each request by its full URL and records every request it saw, headers included.</summary>
internal sealed class ImageHostHandler : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

    public List<HttpRequestMessage> Requests { get; } = [];

    public ImageHostHandler Serve(string url, string contentType, byte[] content, long? declaredLength = null)
    {
        _routes[url] = () =>
        {
            ByteArrayContent body = new(content);
            body.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            if (declaredLength is { } length)
            {
                body.Headers.ContentLength = length;
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = body };
        };
        return this;
    }

    public ImageHostHandler Answer(string url, HttpStatusCode status)
    {
        _routes[url] = () => new HttpResponseMessage(status);
        return this;
    }

    public ImageHostHandler Redirect(string url, string location)
    {
        _routes[url] = () =>
        {
            HttpResponseMessage response = new(HttpStatusCode.Found);
            response.Headers.Location = new Uri(location);
            return response;
        };
        return this;
    }

    public ImageHostHandler Throw(string url, Exception exception)
    {
        _routes[url] = () => throw exception;
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return _routes.TryGetValue(request.RequestUri!.AbsoluteUri, out Func<HttpResponseMessage>? route)
            ? Task.FromResult(route())
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
