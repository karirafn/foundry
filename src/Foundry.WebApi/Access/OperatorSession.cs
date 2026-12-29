using System.Security.Claims;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Foundry.WebApi.Access;

/// <summary>
/// The cookie the operator's browser holds after exchanging the Access Key. It is protected by the Data Protection key
/// ring, so it survives a restart, and carries the key's fingerprint, so replacing the key signs every browser out.
/// </summary>
internal static class OperatorSession
{
    public const string Scheme = "OperatorSession";
    public const string CookieName = "foundry-session";

    private const string AccessKeyFingerprintClaim = "foundry:access-key-fingerprint";
    private const string OperatorName = "operator";

    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    /// <summary>
    /// Registers the scheme and the Access Key it checks against. The key is read on first resolution, which the host
    /// forces at startup so a bad key file fails the start rather than the first sign-in.
    /// </summary>
    public static IServiceCollection AddOperatorSession(this IServiceCollection services)
    {
        services.AddSingleton(sp => new AccessKeyStore(
            AccessKeyStore.FileUnder(sp.GetRequiredService<IHostEnvironment>().ContentRootPath),
            sp.GetRequiredService<ILogger<AccessKeyStore>>()));
        services.AddSingleton(sp => sp.GetRequiredService<AccessKeyStore>().LoadOrCreate());

        services.AddAuthentication(Scheme)
            .AddCookie(Scheme, options =>
            {
                options.Cookie.Name = CookieName;
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.ExpireTimeSpan = Lifetime;
                options.SlidingExpiration = true;

                // The dashboard shows its own sign-in page, so a refusal answers with a status code on every route
                // rather than redirecting to the framework's login or access-denied path.
                options.Events.OnRedirectToLogin = context => Refuse(context, StatusCodes.Status401Unauthorized);
                options.Events.OnRedirectToAccessDenied = context => Refuse(context, StatusCodes.Status403Forbidden);
                options.Events.OnValidatePrincipal = ValidatePrincipalAsync;
            });

        // Every endpoint and hub requires the session unless it opts out with AllowAnonymous, so a new route is private
        // by default. The opt-outs are listed in one integration test.
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder(Scheme).RequireAuthenticatedUser().Build());

        return services;
    }

    public static Task SignInAsync(HttpContext context, AccessKey accessKey)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(accessKey);

        ClaimsIdentity identity = new(
            [new Claim(ClaimTypes.Name, OperatorName), new Claim(AccessKeyFingerprintClaim, accessKey.Fingerprint)],
            Scheme);

        return context.SignInAsync(Scheme, new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = true });
    }

    private static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        AccessKey current = context.HttpContext.RequestServices.GetRequiredService<AccessKey>();
        string? fingerprint = context.Principal?.FindFirst(AccessKeyFingerprintClaim)?.Value;
        if (!current.HasFingerprint(fingerprint))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(Scheme);
        }
    }

    private static Task Refuse(RedirectContext<CookieAuthenticationOptions> context, int status)
    {
        context.Response.StatusCode = status;
        return Task.CompletedTask;
    }
}
