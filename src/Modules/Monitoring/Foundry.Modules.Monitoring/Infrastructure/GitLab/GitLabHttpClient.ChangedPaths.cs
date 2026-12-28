using System.Globalization;
using System.Text.Json;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.Merge;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitLab;

internal sealed partial class GitLabHttpClient
{
    private const int DiffsPerPage = 100;

    // changes_count is capped at "1000+", so a complete list never needs more than 10 pages; the cap only bounds a
    // provider that keeps answering full pages.
    private const int MaxDiffPages = 30;

    /// <summary>
    /// Reads a merge request's head and change count (<c>GET /projects/:id/merge_requests/:merge_request_iid</c>), then
    /// every page of its diffs (<c>GET /projects/:id/merge_requests/:merge_request_iid/diffs</c>), with
    /// <c>old_path</c> and <c>new_path</c>. GitLab fills <c>changes_count</c> asynchronously as a string capped at
    /// <c>"1000+"</c>; anything but a plain number is an incomplete list. A <c>diff_refs.head_sha</c> other than
    /// <c>sha</c> means the diff for the head is not generated yet, a transient failure.
    /// </summary>
    public async Task<Result<ChangedPaths>> GetMergeRequestChangedPathsAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string mergeRequestUrl,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<ChangedPaths>.Fail(GitLabErrors.InvalidBaseUrl);
        }

        if (!TryParseMrIid(mergeRequestUrl, out int mrIid))
        {
            return Result<ChangedPaths>.Fail(GitLabErrors.InvalidMergeRequestUrl);
        }

        string encodedPath = Uri.EscapeDataString(slug.FullPath);
        Uri mergeRequestUri = new(EnsureTrailingSlash(apiBaseUrl), $"projects/{encodedPath}/merge_requests/{mrIid}");

        using HttpRequestMessage request = new(HttpMethod.Get, mergeRequestUri);
        AddCommonHeaders(request, token);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return Result<ChangedPaths>.Fail(ErrorFromNonSuccess(response));
        }

        RecordRestHeadroom(response);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        GitLabMergeRequestChangesDto? mergeRequest = JsonSerializer.Deserialize<GitLabMergeRequestChangesDto>(body, JsonOptions);

        if (string.IsNullOrWhiteSpace(mergeRequest?.Sha))
        {
            return Result<ChangedPaths>.Fail(GitLabErrors.ProviderError("The merge request has no head commit."));
        }

        string head = mergeRequest.Sha;
        if (!string.Equals(mergeRequest.DiffRefs?.HeadSha, head, StringComparison.OrdinalIgnoreCase))
        {
            return Result<ChangedPaths>.Fail(GitLabErrors.DiffNotReady);
        }

        if (ParseChangesCount(mergeRequest.ChangesCount) is not { } expected)
        {
            return Result<ChangedPaths>.Ok(new ChangedPaths(head, [], IsComplete: false));
        }

        List<string> paths = [];
        int fileCount = 0;

        for (int page = 1; page <= MaxDiffPages && fileCount < expected; page++)
        {
            Uri diffsUri = new(
                EnsureTrailingSlash(apiBaseUrl),
                $"projects/{encodedPath}/merge_requests/{mrIid}/diffs?per_page={DiffsPerPage}&page={page}");

            using HttpRequestMessage diffsRequest = new(HttpMethod.Get, diffsUri);
            AddCommonHeaders(diffsRequest, token);

            using HttpResponseMessage diffsResponse = await httpClient.SendAsync(diffsRequest, cancellationToken);

            if (!diffsResponse.IsSuccessStatusCode)
            {
                return Result<ChangedPaths>.Fail(ErrorFromNonSuccess(diffsResponse));
            }

            RecordRestHeadroom(diffsResponse);

            string diffsBody = await diffsResponse.Content.ReadAsStringAsync(cancellationToken);
            List<GitLabDiffPathsDto> diffs = JsonSerializer.Deserialize<List<GitLabDiffPathsDto>>(diffsBody, JsonOptions) ?? [];

            foreach (GitLabDiffPathsDto diff in diffs)
            {
                fileCount++;
                paths.AddRange(new[] { diff.NewPath, diff.OldPath }.OfType<string>().Where(p => p.Length > 0).Distinct(StringComparer.Ordinal));
            }

            if (diffs.Count < DiffsPerPage)
            {
                break;
            }
        }

        return Result<ChangedPaths>.Ok(new ChangedPaths(head, paths, IsComplete: fileCount >= expected));
    }

    private static int? ParseChangesCount(JsonElement? changesCount) =>
        changesCount switch
        {
            { ValueKind: JsonValueKind.String } text when int.TryParse(
                text.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out int count) => count,
            { ValueKind: JsonValueKind.Number } number when number.TryGetInt32(out int count) && count >= 0 => count,
            _ => null,
        };

    private sealed record GitLabMergeRequestChangesDto(string? Sha, GitLabDiffRefsDto? DiffRefs, JsonElement? ChangesCount);

    private sealed record GitLabDiffRefsDto(string? HeadSha);

    private sealed record GitLabDiffPathsDto(string? OldPath, string? NewPath);
}
