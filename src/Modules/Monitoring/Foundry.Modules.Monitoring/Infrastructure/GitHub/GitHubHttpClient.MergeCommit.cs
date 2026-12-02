using System.Text.Json;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

internal sealed partial class GitHubHttpClient
{
    /// <summary>
    /// Reads a merged pull request's <c>merge_commit_sha</c> (<c>GET /repos/{owner}/{repo}/pulls/{pull_number}</c>).
    /// An unmerged pull request still carries the test merge commit GitHub built, so only a set <c>merged_at</c> counts.
    /// </summary>
    public async Task<Result<MergeCommitLookup>> GetMergeCommitAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string pullRequestUrl,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<MergeCommitLookup>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        if (!TryParsePrNumber(pullRequestUrl, out int prNumber))
        {
            return Result<MergeCommitLookup>.Fail(GitHubErrors.InvalidPullRequestUrl);
        }

        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        Uri requestUri = new(EnsureTrailingSlash(apiBaseUrl), $"repos/{owner}/{repo}/pulls/{prNumber}");

        using HttpRequestMessage request = new(HttpMethod.Get, requestUri);
        AddGitHubHeaders(request, token);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return Result<MergeCommitLookup>.Fail(ErrorFromNonSuccess(response));
        }

        RecordRestHeadroom(response);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        GitHubPullRequestMergeDto? pullRequest = JsonSerializer.Deserialize<GitHubPullRequestMergeDto>(body, JsonOptions);

        return pullRequest?.MergedAt is not null && CommitSha.TryFrom(pullRequest.MergeCommitSha, out CommitSha merge)
            ? Result<MergeCommitLookup>.Ok(new MergeCommitLookup.Landed(merge))
            : Result<MergeCommitLookup>.Ok(new MergeCommitLookup.NotLanded());
    }

    private sealed record GitHubPullRequestMergeDto(string? MergedAt, string? MergeCommitSha);
}
