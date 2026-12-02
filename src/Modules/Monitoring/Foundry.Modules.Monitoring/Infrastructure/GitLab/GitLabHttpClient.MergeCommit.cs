using System.Text.Json;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitLab;

internal sealed partial class GitLabHttpClient
{
    /// <summary>
    /// Reads the commit a merged merge request landed as (<c>GET projects/:id/merge_requests/:iid</c>):
    /// <c>merge_commit_sha</c>, else <c>squash_commit_sha</c>, else the head <c>sha</c>, because a fast-forward merge
    /// leaves both empty and lands the head itself. A merge request in any other state has none.
    /// </summary>
    public async Task<Result<MergeCommitLookup>> GetMergeRequestMergeCommitAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string mergeRequestUrl,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<MergeCommitLookup>.Fail(GitLabErrors.InvalidBaseUrl);
        }

        if (!TryParseMrIid(mergeRequestUrl, out int mrIid))
        {
            return Result<MergeCommitLookup>.Fail(GitLabErrors.InvalidMergeRequestUrl);
        }

        string encodedPath = Uri.EscapeDataString(slug.FullPath);
        Uri requestUri = new(EnsureTrailingSlash(apiBaseUrl), $"projects/{encodedPath}/merge_requests/{mrIid}");

        using HttpRequestMessage request = new(HttpMethod.Get, requestUri);
        AddCommonHeaders(request, token);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return Result<MergeCommitLookup>.Fail(ErrorFromNonSuccess(response));
        }

        RecordRestHeadroom(response);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        GitLabMergeRequestMergeDto? mergeRequest = JsonSerializer.Deserialize<GitLabMergeRequestMergeDto>(body, JsonOptions);

        if (ParsePullRequestState(mergeRequest?.State) is not MergeRequestPresence.Merged)
        {
            return Result<MergeCommitLookup>.Ok(new MergeCommitLookup.NotLanded());
        }

        string? landed = mergeRequest!.MergeCommitSha ?? mergeRequest.SquashCommitSha ?? mergeRequest.Sha;
        return CommitSha.TryFrom(landed, out CommitSha merge)
            ? Result<MergeCommitLookup>.Ok(new MergeCommitLookup.Landed(merge))
            : Result<MergeCommitLookup>.Ok(new MergeCommitLookup.NotLanded());
    }

    private sealed record GitLabMergeRequestMergeDto(string? State, string? Sha, string? MergeCommitSha, string? SquashCommitSha);
}
