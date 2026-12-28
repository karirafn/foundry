using System.Text.Json;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.Merge;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

internal sealed partial class GitHubHttpClient
{
    private const int ChangedFilesPerPage = 100;

    // GitHub lists at most 3000 files of a pull request ("List pull requests files", REST docs).
    private const int MaxChangedFilePages = 30;

    /// <summary>
    /// Reads a pull request's head and file count (<c>GET /repos/{owner}/{repo}/pulls/{pull_number}</c>), then every
    /// page of its files (<c>GET /repos/{owner}/{repo}/pulls/{pull_number}/files</c>), with <c>previous_filename</c>
    /// for a rename. Fewer files than <c>changed_files</c>, or no <c>changed_files</c>, is an incomplete list.
    /// </summary>
    public async Task<Result<ChangedPaths>> GetChangedPathsAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string pullRequestUrl,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<ChangedPaths>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        if (!TryParsePrNumber(pullRequestUrl, out int prNumber))
        {
            return Result<ChangedPaths>.Fail(GitHubErrors.InvalidPullRequestUrl);
        }

        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        Uri pullRequestUri = new(EnsureTrailingSlash(apiBaseUrl), $"repos/{owner}/{repo}/pulls/{prNumber}");

        using HttpRequestMessage request = new(HttpMethod.Get, pullRequestUri);
        AddGitHubHeaders(request, token);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return Result<ChangedPaths>.Fail(ErrorFromNonSuccess(response));
        }

        RecordRestHeadroom(response);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        GitHubPullRequestFilesSummaryDto? pullRequest =
            JsonSerializer.Deserialize<GitHubPullRequestFilesSummaryDto>(body, JsonOptions);

        if (string.IsNullOrWhiteSpace(pullRequest?.Head?.Sha))
        {
            return Result<ChangedPaths>.Fail(GitHubErrors.ProviderError("The pull request has no head commit."));
        }

        string head = pullRequest.Head.Sha;
        if (pullRequest.ChangedFiles is not { ValueKind: JsonValueKind.Number } changedFiles
            || !changedFiles.TryGetInt32(out int expected)
            || expected < 0)
        {
            return Result<ChangedPaths>.Ok(new ChangedPaths(head, [], IsComplete: false));
        }

        List<string> paths = [];
        int fileCount = 0;

        for (int page = 1; page <= MaxChangedFilePages && fileCount < expected; page++)
        {
            Uri filesUri = new(
                EnsureTrailingSlash(apiBaseUrl),
                $"repos/{owner}/{repo}/pulls/{prNumber}/files?per_page={ChangedFilesPerPage}&page={page}");

            using HttpRequestMessage filesRequest = new(HttpMethod.Get, filesUri);
            AddGitHubHeaders(filesRequest, token);

            using HttpResponseMessage filesResponse = await httpClient.SendAsync(filesRequest, cancellationToken);

            if (!filesResponse.IsSuccessStatusCode)
            {
                return Result<ChangedPaths>.Fail(ErrorFromNonSuccess(filesResponse));
            }

            RecordRestHeadroom(filesResponse);

            string filesBody = await filesResponse.Content.ReadAsStringAsync(cancellationToken);
            List<GitHubPullRequestFileDto> files =
                JsonSerializer.Deserialize<List<GitHubPullRequestFileDto>>(filesBody, JsonOptions) ?? [];

            foreach (GitHubPullRequestFileDto file in files)
            {
                fileCount++;
                paths.AddRange(new[] { file.Filename, file.PreviousFilename }.OfType<string>().Where(p => p.Length > 0));
            }

            if (files.Count < ChangedFilesPerPage)
            {
                break;
            }
        }

        return Result<ChangedPaths>.Ok(new ChangedPaths(head, paths, IsComplete: fileCount >= expected));
    }

    private sealed record GitHubPullRequestFilesSummaryDto(GitHubPullRequestHeadDto? Head, JsonElement? ChangedFiles);

    private sealed record GitHubPullRequestFileDto(string? Filename, string? PreviousFilename);
}
