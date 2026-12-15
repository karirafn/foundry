using System.Text;
using System.Text.Json;

using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.IssueFiling;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitLab;

internal sealed partial class GitLabHttpClient
{
    private const int LabelPageSize = 100;
    private const int MaxLabelPages = 10;
    private const int RecentIssueCount = 100;

    /// <summary>Lists the project's label names (<c>GET /projects/:id/labels</c>, paged).</summary>
    public async Task<Result<IReadOnlyList<string>>> ListLabelsAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<IReadOnlyList<string>>.Fail(RunPublishingErrors.Permanent(GitLabErrors.InvalidBaseUrl.Message));
        }

        string action = $"Listing the labels of {slug}";
        List<string> names = [];

        for (int page = 1; page <= MaxLabelPages; page++)
        {
            using HttpRequestMessage request = new(
                HttpMethod.Get,
                new Uri(EnsureTrailingSlash(apiBaseUrl), $"{ProjectPath(slug)}/labels?per_page={LabelPageSize}&page={page}"));
            AddCommonHeaders(request, token);

            Result<List<GitLabLabelDto>> read = await SendFilingReadAsync<List<GitLabLabelDto>>(request, action, cancellationToken);

            if (read is not Result<List<GitLabLabelDto>>.Success { Value: var labels })
            {
                return Result<IReadOnlyList<string>>.Fail(((Result<List<GitLabLabelDto>>.Failure)read).Error);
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
    /// Creates an issue (<c>POST /projects/:id/issues</c>) and reads its iid, URL and labels from the response.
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
            return Result<FiledIssue>.Fail(RunPublishingErrors.Permanent(GitLabErrors.InvalidBaseUrl.Message));
        }

        string action = $"Creating an issue on {slug}";

        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(EnsureTrailingSlash(apiBaseUrl), $"{ProjectPath(slug)}/issues"));
        AddCommonHeaders(request, token);
        request.Content = new StringContent(
            JsonSerializer.Serialize(new GitLabIssueWriteDto(title, body, string.Join(',', labels)), JsonOptions),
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
                return Result<FiledIssue>.Fail(ClassifyMergeRequestOpenFailure(response, action));
            }

            RecordRestHeadroom(response);

            string responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            GitLabFiledIssueDto? created = JsonSerializer.Deserialize<GitLabFiledIssueDto>(responseBody, JsonOptions);

            // The marker search finds an issue this call created but could not read back.
            return created is { Iid: > 0, WebUrl: { Length: > 0 } url }
                ? Result<FiledIssue>.Ok(new FiledIssue(created.Iid, url, created.Labels ?? []))
                : Result<FiledIssue>.Fail(RunPublishingErrors.Transient(
                    $"{action}: GitLab accepted the request but returned no issue iid or URL."));
        }
    }

    /// <summary>
    /// Searches the 100 most recently created open issues
    /// (<c>GET /projects/:id/issues?state=opened&amp;order_by=created_at&amp;sort=desc</c>) for a description containing
    /// <paramref name="marker"/>.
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
            return Result<MarkerSearch>.Fail(RunPublishingErrors.Permanent(GitLabErrors.InvalidBaseUrl.Message));
        }

        string action = $"Searching the recent issues of {slug}";

        using HttpRequestMessage request = new(
            HttpMethod.Get,
            new Uri(
                EnsureTrailingSlash(apiBaseUrl),
                $"{ProjectPath(slug)}/issues?state=opened&order_by=created_at&sort=desc&per_page={RecentIssueCount}"));
        AddCommonHeaders(request, token);

        Result<List<GitLabFiledIssueDto>> read = await SendFilingReadAsync<List<GitLabFiledIssueDto>>(request, action, cancellationToken);

        if (read is not Result<List<GitLabFiledIssueDto>>.Success { Value: var issues })
        {
            return Result<MarkerSearch>.Fail(((Result<List<GitLabFiledIssueDto>>.Failure)read).Error);
        }

        GitLabFiledIssueDto? match = issues.FirstOrDefault(issue =>
            issue.Description?.Contains(marker, StringComparison.Ordinal) == true
            && issue is { Iid: > 0, WebUrl.Length: > 0 });

        return match is null
            ? Result<MarkerSearch>.Ok(new MarkerSearch.NotFound())
            : Result<MarkerSearch>.Ok(new MarkerSearch.Found(new FiledIssue(match.Iid, match.WebUrl!, match.Labels ?? [])));
    }

    private static string ProjectPath(RepositorySlug slug) => $"projects/{Uri.EscapeDataString(slug.FullPath)}";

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
                return Result<T>.Fail(ClassifyMergeRequestOpenFailure(response, action));
            }

            RecordRestHeadroom(response);

            string responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

            try
            {
                return Result<T>.Ok(JsonSerializer.Deserialize<T>(responseBody, JsonOptions) ?? new T());
            }
            catch (JsonException)
            {
                return Result<T>.Fail(RunPublishingErrors.Transient($"{action}: GitLab returned a response that is not valid JSON."));
            }
        }
    }

    private sealed record GitLabIssueWriteDto(string Title, string Description, string Labels);

    private sealed record GitLabLabelDto(string? Name);

    private sealed record GitLabFiledIssueDto(int Iid, string? WebUrl, string? Description, IReadOnlyList<string>? Labels);
}
