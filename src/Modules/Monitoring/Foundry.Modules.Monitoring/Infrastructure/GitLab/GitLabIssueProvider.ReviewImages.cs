using System.Text.RegularExpressions;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.ReviewImages;

namespace Foundry.Modules.Monitoring.Infrastructure.GitLab;

internal sealed partial class GitLabIssueProvider
{
    private const string ApiSuffix = "/api/v4";

    // GitLab writes an upload into markdown as /uploads/<32-hex secret>/<file>, relative to the project. The web URL
    // needs a browser session on a private project, so it is fetched through the project uploads API with the token.
    public ReviewImageRequest? ResolveReviewImage(RepositorySlug slug, string link)
    {
        string? path = ProjectRelativePath(slug, link);
        if (path is null || UploadPath().Match(path) is not { Success: true } match)
        {
            return null;
        }

        string apiRoot = apiBaseUrl.AbsoluteUri.TrimEnd('/');
        Uri url = new(
            $"{apiRoot}/projects/{Uri.EscapeDataString(slug.FullPath)}/uploads/{match.Groups["secret"].Value}/{match.Groups["file"].Value}");
        return new ReviewImageRequest(url, new ReviewImageCredential("PRIVATE-TOKEN", token));
    }

    // A relative link is the project's own; an absolute one counts only on this instance and under this project.
    private string? ProjectRelativePath(RepositorySlug slug, string link)
    {
        if (link.StartsWith("/uploads/", StringComparison.Ordinal))
        {
            return link;
        }

        if (!Uri.TryCreate(link, UriKind.Absolute, out Uri? url)
            || url.Scheme != apiBaseUrl.Scheme
            || !string.IsNullOrEmpty(url.UserInfo)
            || !string.IsNullOrEmpty(url.Query)
            || !string.Equals(url.Host, apiBaseUrl.Host, StringComparison.OrdinalIgnoreCase)
            || url.Port != apiBaseUrl.Port)
        {
            return null;
        }

        string apiPath = apiBaseUrl.AbsolutePath.TrimEnd('/');
        string webRoot = apiPath.EndsWith(ApiSuffix, StringComparison.OrdinalIgnoreCase) ? apiPath[..^ApiSuffix.Length] : apiPath;
        string projectRoot = $"{webRoot}/{slug.FullPath}";

        return url.AbsolutePath.StartsWith(projectRoot + "/uploads/", StringComparison.OrdinalIgnoreCase)
            ? url.AbsolutePath[projectRoot.Length..]
            : null;
    }

    [GeneratedRegex(@"^/uploads/(?<secret>[0-9a-f]{32})/(?<file>[^/?#]+)$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UploadPath();
}
