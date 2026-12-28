using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Runs;

/// <summary>Provider web URLs the API derives from a run's pull request URL, so the dashboard never composes one.</summary>
internal static class ProviderUrls
{
    private const string GitHubPullSegment = "/pull/";
    private const string GitLabMergeRequestSegment = "/-/merge_requests/";

    /// <summary>
    /// The web URL of <paramref name="sha"/> in the repository of <paramref name="pullRequestUrl"/>, or
    /// <see langword="null"/> when there is no pull request to derive the repository from.
    /// </summary>
    public static string? CommitUrl(string? pullRequestUrl, CommitSha sha) =>
        RepositoryPageUrl(pullRequestUrl, "commit", sha.Value);

    /// <summary>
    /// The web URL of the file at <paramref name="path"/> as of <paramref name="sha"/>, in the repository of
    /// <paramref name="pullRequestUrl"/>, or <see langword="null"/> when there is no pull request to derive it from.
    /// </summary>
    public static string? FileUrl(string? pullRequestUrl, CommitSha sha, string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        string encodedPath = string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        return RepositoryPageUrl(pullRequestUrl, "blob", $"{sha.Value}/{encodedPath}");
    }

    // GitHub serves <repo>/<page>/<rest>; GitLab serves <project>/-/<page>/<rest>.
    private static string? RepositoryPageUrl(string? pullRequestUrl, string page, string rest)
    {
        if (pullRequestUrl is null)
        {
            return null;
        }

        int gitLab = pullRequestUrl.IndexOf(GitLabMergeRequestSegment, StringComparison.Ordinal);
        if (gitLab > 0)
        {
            return $"{pullRequestUrl[..gitLab]}/-/{page}/{rest}";
        }

        int gitHub = pullRequestUrl.IndexOf(GitHubPullSegment, StringComparison.Ordinal);
        return gitHub > 0 ? $"{pullRequestUrl[..gitHub]}/{page}/{rest}" : null;
    }
}
