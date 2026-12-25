using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Access.SessionRequirementTests;

/// <summary>
/// Every endpoint requires the Operator Session unless it opts out. The opt-outs are signing in, readiness, and the
/// ingress routes, which check their own callers. The test host runs as Testing, so the Development-only health
/// endpoints are not mapped here.
/// </summary>
public sealed class AnonymousEndpoints : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public void AreOnlySignInReadinessAndTheIngressRoutes()
    {
        // Arrange
        EndpointDataSource endpoints = _factory.Services.GetRequiredService<EndpointDataSource>();

        // Act
        string[] anonymous =
        [
            .. endpoints.Endpoints
                .OfType<RouteEndpoint>()
                .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
                .Select(Describe)
                .Order(StringComparer.Ordinal),
        ];

        // Assert
        anonymous.ShouldBe(
        [
            "* /package-sources/{sourceId:guid}/{**upstreamPath}",
            "* /ready",
            "GET /webhooks/probe/{code}",
            "POST /api/session",
            "POST /webhooks/github/{hookId}",
            "POST /webhooks/gitlab/{hookId}",
        ]);
    }

    private static string Describe(RouteEndpoint endpoint)
    {
        IReadOnlyList<string>? methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
        string method = methods is null || methods.Count == 0 ? "*" : string.Join(',', methods);
        return $"{method} {endpoint.RoutePattern.RawText}";
    }
}
