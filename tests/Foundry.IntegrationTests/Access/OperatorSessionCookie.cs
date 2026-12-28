using System.Net.Http.Json;

using Foundry.WebApi.Access;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace Foundry.IntegrationTests.Access;

/// <summary>For tests that build requests by hand through <c>TestServer.SendAsync</c> and still act as the operator.</summary>
internal static class OperatorSessionCookie
{
    /// <summary>Signs in on the host's own address and returns the session cookie as a request would send it.</summary>
    internal static async Task<string> SignInAsync(WebApplicationFactory<Program> factory)
    {
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false,
        });
        using HttpResponseMessage signIn = await client.PostAsJsonAsync(
            new Uri("/api/session", UriKind.Relative),
            new { accessKey = factory.Services.GetRequiredService<AccessKey>().Value },
            TestContext.Current.CancellationToken);
        signIn.EnsureSuccessStatusCode();

        return signIn.Headers.GetValues("Set-Cookie")
            .Single(value => value.StartsWith(OperatorSession.CookieName + "=", StringComparison.Ordinal))
            .Split(';')[0];
    }
}
