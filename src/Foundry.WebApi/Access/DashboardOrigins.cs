using Microsoft.Extensions.Configuration;

namespace Foundry.WebApi.Access;

/// <summary>
/// The origins the dashboard is served from: the Angular dev server's, plus any listed under
/// <see cref="ConfigurationKey"/>. Each is held as <c>scheme://host[:port]</c> in lower case, the form a browser
/// sends in its <c>Origin</c> header.
/// </summary>
internal sealed class DashboardOrigins
{
    public const string ConfigurationKey = "Access:AllowedOrigins";

    private static readonly string[] BuiltInOrigins = ["http://localhost:4200", "http://127.0.0.1:4200"];
    private static readonly string[] LoopbackHosts = ["localhost", "127.0.0.1", "[::1]"];

    private readonly HashSet<string> _origins;
    private readonly HashSet<string> _hosts;

    private DashboardOrigins(IEnumerable<Uri> origins)
    {
        Uri[] all = [.. origins];
        _origins = new HashSet<string>(all.Select(Normalise), StringComparer.OrdinalIgnoreCase);
        _hosts = new HashSet<string>(LoopbackHosts.Concat(all.Select(o => o.Host)), StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyCollection<string> Origins => _origins;

    /// <summary>Reads <see cref="ConfigurationKey"/>; an entry that is not an origin throws, naming the key and the entry.</summary>
    public static DashboardOrigins FromConfiguration(IConfiguration configuration)
    {
        IEnumerable<string?> configured = configuration.GetSection(ConfigurationKey).GetChildren().Select(c => c.Value);
        return new DashboardOrigins(BuiltInOrigins.Concat(configured).Select(Parse));
    }

    /// <summary>Whether <paramref name="host"/>, a host name without its port, is one the dashboard is reached by.</summary>
    public bool AllowsHost(string host) => _hosts.Contains(host);

    public bool AllowsOrigin(string origin) => _origins.Contains(origin);

    private static Uri Parse(string? entry)
    {
        if (!Uri.TryCreate(entry, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || uri.UserInfo.Length > 0
            || uri.AbsolutePath != "/"
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0)
        {
            throw new InvalidOperationException(
                $"'{entry}' under {ConfigurationKey} is not an origin. Each entry must be an absolute http or https URL " +
                "with no path, query or fragment, such as https://foundry.example.com:8443.");
        }

        return uri;
    }

    private static string Normalise(Uri origin) => origin.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
}
