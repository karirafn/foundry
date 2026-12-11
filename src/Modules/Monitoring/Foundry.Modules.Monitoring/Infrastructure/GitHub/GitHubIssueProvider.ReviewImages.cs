using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.ReviewImages;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

internal sealed partial class GitHubIssueProvider
{
    // github.com serves private uploads from this host behind a signed, short-lived URL: the URL is the credential, so
    // the token is never sent there.
    private const string PrivateUserImagesHost = "private-user-images.githubusercontent.com";
    private const string PublicApiHost = "api.github.com";

    public ReviewImageRequest? ResolveReviewImage(RepositorySlug slug, string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out Uri? url) || url.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(url.UserInfo))
        {
            return null;
        }

        Uri webBase = WebBaseUrl();

        if (string.Equals(url.Host, PrivateUserImagesHost, StringComparison.OrdinalIgnoreCase)
            && string.Equals(webBase.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return new ReviewImageRequest(url, Credential: null);
        }

        if (!string.Equals(url.Host, webBase.Host, StringComparison.OrdinalIgnoreCase) || url.Port != webBase.Port)
        {
            return null;
        }

        string path = url.AbsolutePath;
        string root = webBase.AbsolutePath.TrimEnd('/');
        string userAttachments = $"{root}/user-attachments/assets/";
        string repositoryAssets = $"{root}/{slug.Owner}/{slug.Name}/assets/";

        bool isUpload = (path.StartsWith(userAttachments, StringComparison.Ordinal) && path.Length > userAttachments.Length)
            || (path.StartsWith(repositoryAssets, StringComparison.OrdinalIgnoreCase) && path.Length > repositoryAssets.Length);

        return isUpload
            ? new ReviewImageRequest(url, new ReviewImageCredential("Authorization", $"Bearer {token}"))
            : null;
    }

    // The web host the uploads live on: github.com for the public API, the Enterprise Server's own root otherwise.
    private Uri WebBaseUrl()
    {
        if (string.Equals(apiBaseUrl.Host, PublicApiHost, StringComparison.OrdinalIgnoreCase))
        {
            return new Uri("https://github.com/");
        }

        string path = apiBaseUrl.AbsolutePath.TrimEnd('/');
        const string ApiSuffix = "/api/v3";
        if (path.EndsWith(ApiSuffix, StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^ApiSuffix.Length];
        }

        return new UriBuilder(apiBaseUrl.Scheme, apiBaseUrl.Host, apiBaseUrl.Port, path + "/").Uri;
    }
}
