using System.Net;
using System.Text;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure;

internal sealed class FakeHandler(HttpStatusCode statusCode, string responseBody) : DelegatingHandler
{
    private readonly List<(string PathContains, HttpStatusCode StatusCode, string Body)> _routes = [];
    private readonly List<(string Path, HttpStatusCode StatusCode, string Body)> _exactRoutes = [];
    private readonly List<(string PathContains, Func<Exception> ExceptionFactory)> _throwingRoutes = [];
    private readonly List<HttpRequestMessage> _allRequests = [];

    public HttpRequestMessage? LastRequest { get; private set; }
    public string? LastRequestBody { get; private set; }
    public IReadOnlyList<HttpRequestMessage> AllRequests => _allRequests;
    public Dictionary<string, string> ResponseHeaders { get; } = new();

    public FakeHandler WithRoute(string pathContains, HttpStatusCode routeStatusCode, string body)
    {
        _routes.Add((pathContains, routeStatusCode, body));
        return this;
    }

    /// <summary>Answers a request whose path is exactly <paramref name="path"/>, before any contains-route.</summary>
    public FakeHandler WithExactRoute(string path, HttpStatusCode routeStatusCode, string body)
    {
        _exactRoutes.Add((path, routeStatusCode, body));
        return this;
    }

    public FakeHandler WithThrowingRoute(string pathContains, Func<Exception> exceptionFactory)
    {
        _throwingRoutes.Add((pathContains, exceptionFactory));
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        LastRequest = request;
        _allRequests.Add(request);

        string requestPath = request.RequestUri?.AbsolutePath ?? string.Empty;

        foreach ((string pathContains, Func<Exception> exceptionFactory) in _throwingRoutes)
        {
            if (requestPath.Contains(pathContains, StringComparison.Ordinal))
            {
                throw exceptionFactory();
            }
        }

        if (request.Content is not null)
        {
            LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
        }

        string path = request.RequestUri?.AbsolutePath ?? string.Empty;

        (HttpStatusCode resolvedStatus, string resolvedBody) = ResolveResponse(path);

        HttpResponseMessage response = new(resolvedStatus)
        {
            Content = new StringContent(resolvedBody, Encoding.UTF8, "application/json"),
        };

        foreach (KeyValuePair<string, string> header in ResponseHeaders)
        {
            response.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return response;
    }

    private (HttpStatusCode Status, string Body) ResolveResponse(string path)
    {
        foreach ((string exactPath, HttpStatusCode routeStatus, string routeBody) in _exactRoutes)
        {
            if (string.Equals(path, exactPath, StringComparison.Ordinal))
            {
                return (routeStatus, routeBody);
            }
        }

        foreach ((string pathContains, HttpStatusCode routeStatus, string routeBody) in _routes)
        {
            if (path.Contains(pathContains, StringComparison.Ordinal))
            {
                return (routeStatus, routeBody);
            }
        }

        return (statusCode, responseBody);
    }
}
