using System.Net.Http.Json;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace Foundry.IntegrationTests.Access.OperatorSessionTests;

internal static class OperatorSessionRequests
{
    internal const string CookieName = "foundry-session";

    private static readonly Uri SessionPath = new("/api/session", UriKind.Relative);

    internal static string ReadAccessKey(FoundryWebAppFactory factory) => File.ReadAllText(factory.AccessKeyFile.FullName).Trim();

    internal static Task<HttpResponseMessage> SignInAsync(HttpClient client, string? accessKey) =>
        client.PostAsJsonAsync(SessionPath, new { accessKey }, TestContext.Current.CancellationToken);

    internal static Task<HttpResponseMessage> PostAsync(HttpClient client, HttpContent? content) =>
        client.PostAsync(SessionPath, content, TestContext.Current.CancellationToken);

    /// <summary>Signs in with the host's own key and returns the session cookie as a request would send it.</summary>
    internal static async Task<string> SignInForCookieAsync(FoundryWebAppFactory factory)
    {
        using HttpClient client = factory.CreateClient();
        using HttpResponseMessage response = await SignInAsync(client, ReadAccessKey(factory));
        response.EnsureSuccessStatusCode();
        return SessionSetCookie(response)!.Split(';')[0];
    }

    internal static string? SessionSetCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values)
            ? values.SingleOrDefault(value => value.StartsWith(CookieName + "=", StringComparison.Ordinal))
            : null;

    /// <summary>Runs the host's default authentication scheme against a request that carries <paramref name="cookie"/>.</summary>
    internal static async Task<AuthenticateResult> AuthenticateAsync(FoundryWebAppFactory factory, string cookie)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        DefaultHttpContext context = new() { RequestServices = scope.ServiceProvider };
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("localhost");
        context.Request.Headers.Cookie = cookie;

        return await context.AuthenticateAsync();
    }
}
