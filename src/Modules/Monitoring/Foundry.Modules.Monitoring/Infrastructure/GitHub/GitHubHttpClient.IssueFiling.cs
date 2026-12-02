using System.Text;
using System.Text.Json;

using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.IssueFiling;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

internal sealed partial class GitHubHttpClient
{
    private const int LabelPageSize = 100;
    private const int MaxLabelPages = 10;
    private const int RecentIssueCount = 100;

    /// <summary>Lists the repository's label names (<c>GET /repos/{owner}/{repo}/labels</c>, paged).</summary>
    public async Task<Result<IReadOnlyList<string>>> ListLabelsAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<IReadOnlyList<string>>.Fail(RunPublishingErrors.Permanent(GitHubErrors.InvalidBaseUrl.Message));
        }

        string action = $"Listing the labels of {slug}";
        List<string> names = [];

        for (int page = 1; page <= MaxLabelPages; page++)
        {
            using HttpRequestMessage request = new(
                HttpMethod.Get,
                new Uri(EnsureTrailingSlash(apiBaseUrl), $"{RepositoryPath(slug)}/labels?per_page={LabelPageSize}&page={page}"));
            AddGitHubHeaders(request, token);

            Result<List<GitHubLabelDto>> read = await SendFilingReadAsync<List<GitHubLabelDto>>(request, action, cancellationToken);

            if (read is not Result<List<GitHubLabelDto>>.Success { Value: var labels })
            {
                return Result<IReadOnlyList<string>>.Fail(((Result<List<GitHubLabelDto>>.Failure)read).Error);
            }

            names.AddRange(labels.Select(label => label.Name).OfType<string>());

            if (labels.Count < LabelPageSize)
            {
                break;
            }
        }

        return Result<IReadOnlyList<string>>.Ok(names);
    }

    /// <summary>
    /// Creates an issue (<c>POST /repos/{owner}/{repo}/issues</c>) and reads its number, URL and labels from the
    /// response. A 404 or a non-rate-limit 403 is a refusal of the token.
    /// </summary>
    public async Task<Result<FiledIssue>> CreateIssueAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string title,
        string body,
        IReadOnlyList<string> labels,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<FiledIssue>.Fail(RunPublishingErrors.Permanent(GitHubErrors.InvalidBaseUrl.Message));
        }

        string action = $"Creating an issue on {slug}";

        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(EnsureTrailingSlash(apiBaseUrl), $"{RepositoryPath(slug)}/issues"));
        AddGitHubHeaders(request, token);
        request.Content = new StringContent(
            JsonSerializer.Serialize(new GitHubIssueWriteDto(title, body, labels), JsonOptions),
            Encoding.UTF8,
            "application/json");

        Result<HttpResponseMessage> sent = await SendPublishingRequestAsync(request, action, cancellationToken);
        if (sent is not Result<HttpResponseMessage>.Success { Value: { } response })
        {
            return Result<FiledIssue>.Fail(((Result<HttpResponseMessage>.Failure)sent).Error);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                return Result<FiledIssue>.Fail(ClassifyPullRequestOpenFailure(response, action));
            }

            RecordRestHeadroom(response);

            string responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            GitHubFiledIssueDto? created = JsonSerializer.Deserialize<GitHubFiledIssueDto>(responseBody, JsonOptions);

            // The marker search finds an issue this call created but could not read back.
            return created is { Number: > 0, HtmlUrl: { Length: > 0 } url }
                ? Result<FiledIssue>.Ok(ToFiledIssue(created, url))
                : Result<FiledIssue>.Fail(RunPublishingErrors.Transient(
                    $"{action}: GitHub accepted the request but returned no issue number or URL."));
        }
    }

    /// <summary>
    /// Searches the 100 most recently created issues in any state
    /// (<c>GET /repos/{owner}/{repo}/issues?state=all&amp;sort=created&amp;direction=desc</c>), skipping pull requests,
    /// for a body containing <paramref name="marker"/>.
    /// </summary>
    public async Task<Result<MarkerSearch>> FindIssueByMarkerAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string marker,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<MarkerSearch>.Fail(RunPublishingErrors.Permanent(GitHubErrors.InvalidBaseUrl.Message));
        }

        string action = $"Searching the recent issues of {slug}";

        using HttpRequestMessage request = new(
            HttpMethod.Get,
            new Uri(
                EnsureTrailingSlash(apiBaseUrl),
                $"{RepositoryPath(slug)}/issues?state=all&sort=created&direction=desc&per_page={RecentIssueCount}"));
        AddGitHubHeaders(request, token);

        Result<List<GitHubFiledIssueDto>> read = await SendFilingReadAsync<List<GitHubFiledIssueDto>>(request, action, cancellationToken);

        if (read is not Result<List<GitHubFiledIssueDto>>.Success { Value: var issues })
        {
            return Result<MarkerSearch>.Fail(((Result<List<GitHubFiledIssueDto>>.Failure)read).Error);
        }

        GitHubFiledIssueDto? match = issues.FirstOrDefault(issue =>
            issue.PullRequest is null
            && issue.Body?.Contains(marker, StringComparison.Ordinal) == true
            && issue is { Number: > 0, HtmlUrl.Length: > 0 });

        return match is null
            ? Result<MarkerSearch>.Ok(new MarkerSearch.NotFound())
            : Result<MarkerSearch>.Ok(new MarkerSearch.Found(ToFiledIssue(match, match.HtmlUrl!)));
    }

    private static string RepositoryPath(RepositorySlug slug) =>
        $"repos/{Uri.EscapeDataString(slug.Owner)}/{Uri.EscapeDataString(slug.Name)}";

    private static FiledIssue ToFiledIssue(GitHubFiledIssueDto issue, string url) =>
        new(issue.Number, url, [.. (issue.Labels ?? []).Select(label => label.Name).OfType<string>()]);

    private async Task<Result<T>> SendFilingReadAsync<T>(
        HttpRequestMessage request,
        string action,
        CancellationToken cancellationToken)
        where T : class, new()
    {
        Result<HttpResponseMessage> sent = await SendPublishingRequestAsync(request, action, cancellationToken);
        if (sent is not Result<HttpResponseMessage>.Success { Value: { } response })
        {
            return Result<T>.Fail(((Result<HttpResponseMessage>.Failure)sent).Error);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                return Result<T>.Fail(ClassifyPullRequestOpenFailure(response, action));
            }

            RecordRestHeadroom(response);

            string responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

            try
            {
                return Result<T>.Ok(JsonSerializer.Deserialize<T>(responseBody, JsonOptions) ?? new T());
            }
            catch (JsonException)
            {
                return Result<T>.Fail(RunPublishingErrors.Transient($"{action}: GitHub returned a response that is not valid JSON."));
            }
        }
    }

    private sealed record GitHubIssueWriteDto(string Title, string Body, IReadOnlyList<string> Labels);

    private sealed record GitHubLabelDto(string? Name);

    private sealed record GitHubFiledIssueDto(
        int Number,
        string? HtmlUrl,
        string? Body,
        IReadOnlyList<GitHubLabelDto>? Labels,
        JsonElement? PullRequest);
}
