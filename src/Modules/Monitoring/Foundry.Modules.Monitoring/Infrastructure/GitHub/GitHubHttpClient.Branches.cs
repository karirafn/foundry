using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Accounts.Tokens;
using Foundry.Modules.Monitoring.Features.Polling;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

internal sealed partial class GitHubHttpClient
{
    private const int MaxPermissionsLength = 200;
    public Task<Result<string>> GetDefaultBranchAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Task.FromResult(Result<string>.Fail(GitHubErrors.InvalidBaseUrl));
        }

        return defaultBranchCache.GetOrFetchAsync(
            apiBaseUrl,
            slug,
            () => FetchDefaultBranchAsync(apiBaseUrl, slug, token, cancellationToken));
    }

    private async Task<Result<string>> FetchDefaultBranchAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        string relativePath = $"repos/{owner}/{repo}";
        Uri requestUri = new(EnsureTrailingSlash(apiBaseUrl), relativePath);

        using HttpRequestMessage request = new(HttpMethod.Get, requestUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", ApiVersion);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Foundry", null));

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return Result<string>.Fail(ErrorFromNonSuccess(response));
        }

        RecordRestHeadroom(response);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        GitHubRepositoryInfoDto? dto = JsonSerializer.Deserialize<GitHubRepositoryInfoDto>(body, JsonOptions);

        return Result<string>.Ok(dto?.DefaultBranch ?? string.Empty);
    }

    public async Task<Result<bool>> CreateBranchAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string defaultBranch,
        string branchName,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<bool>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        string encodedBranch = Uri.EscapeDataString(defaultBranch);

        string getRefPath = $"repos/{owner}/{repo}/git/refs/heads/{encodedBranch}";
        Uri getRefUri = new(EnsureTrailingSlash(apiBaseUrl), getRefPath);

        using HttpRequestMessage getRefRequest = new(HttpMethod.Get, getRefUri);
        getRefRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        getRefRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        getRefRequest.Headers.Add("X-GitHub-Api-Version", ApiVersion);
        getRefRequest.Headers.UserAgent.Add(new ProductInfoHeaderValue("Foundry", null));

        using HttpResponseMessage getRefResponse = await httpClient.SendAsync(getRefRequest, cancellationToken);

        if (!getRefResponse.IsSuccessStatusCode)
        {
            return Result<bool>.Fail(ErrorFromNonSuccess(getRefResponse));
        }

        RecordRestHeadroom(getRefResponse);

        string getRefBody = await getRefResponse.Content.ReadAsStringAsync(cancellationToken);
        GitHubGitRefDto? gitRef = JsonSerializer.Deserialize<GitHubGitRefDto>(getRefBody, JsonOptions);
        string sha = gitRef?.Object?.Sha ?? string.Empty;

        string createRefsPath = $"repos/{owner}/{repo}/git/refs";
        Uri createRefsUri = new(EnsureTrailingSlash(apiBaseUrl), createRefsPath);

        string createBody = JsonSerializer.Serialize(
            new { @ref = $"refs/heads/{branchName}", sha },
            JsonOptions);

        using HttpRequestMessage createRefRequest = new(HttpMethod.Post, createRefsUri);
        createRefRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        createRefRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        createRefRequest.Headers.Add("X-GitHub-Api-Version", ApiVersion);
        createRefRequest.Headers.UserAgent.Add(new ProductInfoHeaderValue("Foundry", null));
        createRefRequest.Content = new StringContent(createBody, Encoding.UTF8, "application/json");

        using HttpResponseMessage createRefResponse = await httpClient.SendAsync(createRefRequest, cancellationToken);

        if (createRefResponse.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            RecordRestHeadroom(createRefResponse);
            return Result<bool>.Ok(false);
        }

        if (!createRefResponse.IsSuccessStatusCode)
        {
            Error branchError = await ErrorFromBranchCreationFailureAsync(createRefResponse, slug, cancellationToken);
            return Result<bool>.Fail(branchError);
        }

        RecordRestHeadroom(createRefResponse);
        return Result<bool>.Ok(true);
    }

    /// <summary>
    /// Deletes <paramref name="branchName"/> from the repository. Returns <c>true</c> when the
    /// branch was deleted and <c>false</c> when it was already absent (404 or 422 "Reference does
    /// not exist"), so a repeated discard is idempotent.
    /// </summary>
    public async Task<Result<bool>> DeleteBranchAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string branchName,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<bool>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        // Encode each segment but keep the '/' separators: the git refs API addresses a ref by path.
        string encodedBranch = string.Join('/', branchName.Split('/').Select(Uri.EscapeDataString));
        string relativePath = $"repos/{owner}/{repo}/git/refs/heads/{encodedBranch}";
        Uri requestUri = new(EnsureTrailingSlash(apiBaseUrl), relativePath);

        using HttpRequestMessage request = new(HttpMethod.Delete, requestUri);
        AddGitHubHeaders(request, token);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity)
        {
            RecordRestHeadroom(response);
            return Result<bool>.Ok(false);
        }

        if (!response.IsSuccessStatusCode)
        {
            return Result<bool>.Fail(ErrorFromNonSuccess(response));
        }

        RecordRestHeadroom(response);
        return Result<bool>.Ok(true);
    }

    /// <summary>
    /// Reads where <paramref name="branchName"/> points with <c>GET repos/{owner}/{repo}/git/ref/heads/{branch}</c>
    /// (the singular <c>ref</c>, which matches the ref exactly). GitHub answers 404 when the ref does not exist, which
    /// is <see cref="BranchHead.Absent"/>; any other non-success response fails.
    /// </summary>
    public async Task<Result<BranchHead>> GetBranchHeadAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string branchName,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<BranchHead>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        // Encode each segment but keep the '/' separators: the git refs API addresses a ref by path.
        string encodedBranch = string.Join('/', branchName.Split('/').Select(Uri.EscapeDataString));
        string relativePath = $"repos/{owner}/{repo}/git/ref/heads/{encodedBranch}";
        Uri requestUri = new(EnsureTrailingSlash(apiBaseUrl), relativePath);

        using HttpRequestMessage request = new(HttpMethod.Get, requestUri);
        AddGitHubHeaders(request, token);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (response.StatusCode is HttpStatusCode.NotFound)
        {
            RecordRestHeadroom(response);
            return Result<BranchHead>.Ok(new BranchHead.Absent());
        }

        if (!response.IsSuccessStatusCode)
        {
            return Result<BranchHead>.Fail(ErrorFromNonSuccess(response));
        }

        RecordRestHeadroom(response);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        string? sha = JsonSerializer.Deserialize<GitHubRefDto>(body, JsonOptions)?.Object?.Sha;

        return sha is not null && GitObjectIdRegex().IsMatch(sha)
            ? Result<BranchHead>.Ok(new BranchHead.Present(sha))
            : Result<BranchHead>.Fail(GitHubErrors.ProviderError("GitHub returned a branch ref without a commit SHA."));
    }

    public async Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string defaultBranch,
        string branchName,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<BranchCommitSummary>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        string encodedDefault = Uri.EscapeDataString(defaultBranch);
        string encodedBranch = Uri.EscapeDataString(branchName);
        string relativePath = $"repos/{owner}/{repo}/compare/{encodedDefault}...{encodedBranch}";
        Uri requestUri = new(EnsureTrailingSlash(apiBaseUrl), relativePath);

        using HttpRequestMessage request = new(HttpMethod.Get, requestUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", ApiVersion);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Foundry", null));

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return Result<BranchCommitSummary>.Fail(ErrorFromNonSuccess(response));
        }

        RecordRestHeadroom(response);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        GitHubCompareDto? dto = JsonSerializer.Deserialize<GitHubCompareDto>(body, JsonOptions);

        int commitCount = dto?.AheadBy ?? 0;
        IReadOnlyList<GitHubCommitRefDto> commits = dto?.Commits ?? [];
        string? rawSha = commitCount > 0 && commits.Count > 0 ? commits[^1].Sha : null;
        string? latestSha = rawSha is not null && GitObjectIdRegex().IsMatch(rawSha) ? rawSha : null;

        return Result<BranchCommitSummary>.Ok(new BranchCommitSummary(commitCount, latestSha));
    }

    public async Task<Result<MergeRequestByBranch>> GetMergeRequestByBranchAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string branchName,
        string token,
        CommitSha? publishedHead,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<MergeRequestByBranch>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        string encodedHead = Uri.EscapeDataString($"{slug.Owner}:{branchName}");
        // GitHub retains the head.ref metadata on a PR record after the source branch is deleted,
        // so ?head={owner}:{branch}&state=all returns the merged PR even when the branch is gone.
        // API version: 2026-03-10 (set in AddGitHubHeaders via X-GitHub-Api-Version header).
        string relativePath = $"repos/{owner}/{repo}/pulls?head={encodedHead}&state=all";
        Uri requestUri = new(EnsureTrailingSlash(apiBaseUrl), relativePath);

        using HttpRequestMessage request = new(HttpMethod.Get, requestUri);
        AddGitHubHeaders(request, token);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return Result<MergeRequestByBranch>.Fail(ErrorFromNonSuccess(response));
        }

        RecordRestHeadroom(response);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        List<GitHubPullRequestStateDto>? dtos =
            JsonSerializer.Deserialize<List<GitHubPullRequestStateDto>>(body, JsonOptions);

        List<MergeRequestCandidate> candidates = (dtos ?? []).Select(ToCandidate).ToList();

        return Result<MergeRequestByBranch>.Ok(MergeRequestSelection.Select(candidates, publishedHead));
    }

    private static MergeRequestCandidate ToCandidate(GitHubPullRequestStateDto dto)
    {
        MergeRequestPresence presence =
            ParseRestPullRequestState(dto.State, dto.MergedAt) ?? MergeRequestPresence.Closed;
        CommitSha? head = CommitSha.TryFrom(dto.Head?.Sha, out CommitSha sha) ? sha : null;

        return new MergeRequestCandidate(presence, dto.HtmlUrl, dto.UpdatedAt, head);
    }

    // Matches a SHA-1 hex object id (up to 40 hex chars), deliberately aligned with the
    // HasMaxLength(40) column on ActiveRun.LastObservedCommitSha. The bound is intentionally
    // NOT widened to {1,64} for SHA-256: a 64-char SHA-256 id would exceed the storage column
    // and reintroduce the oversized-value persistence risk this guard was added to prevent.
    // Supporting SHA-256 requires widening the storage column first (out of scope). Treating
    // an out-of-range value (including a 64-char SHA-256 id) as absent is the safe behavior —
    // the SHA is a change-detection key only, so a missing value causes a re-fetch, not data loss.
    [GeneratedRegex(@"^[0-9a-fA-F]{1,40}$")]
    private static partial Regex GitObjectIdRegex();

    private static async Task<Error> ErrorFromBranchCreationFailureAsync(
        HttpResponseMessage response,
        RepositorySlug slug,
        CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.Forbidden && IsRateLimited(response))
        {
            return GitHubErrors.RateLimitExhausted;
        }

        if (response.StatusCode != HttpStatusCode.Forbidden)
        {
            return ErrorFromNonSuccess(response);
        }

        if (response.Headers.TryGetValues("X-Accepted-GitHub-Permissions", out IEnumerable<string>? permValues))
        {
            string permissions = TruncateWithEllipsis(string.Join(", ", permValues), MaxPermissionsLength);
            string message = $"Branch pre-creation on {slug} returned 403 — token lacks {permissions}. " +
                $"Pending organization approval may also prevent access (fine-grained PATs require org approval).";
            return GitHubErrors.ProviderError(message);
        }

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        GitHubErrorBodyDto? errorDto = DeserializeErrorBody(body);
        string rawBodyMessage = errorDto?.Message ?? body;
        string bodyMessage = TruncateWithEllipsis(RedactSecrets(rawBodyMessage), MaxBranchErrorBodyLength);
        return GitHubErrors.ProviderError($"Branch pre-creation on {slug} returned 403 — {bodyMessage}");
    }

    private sealed record GitHubRepositoryInfoDto(string DefaultBranch);

    private sealed record GitHubGitRefDto(GitHubGitObjectDto? Object);

    private sealed record GitHubGitObjectDto(string Sha);

    private sealed record GitHubCompareDto(
        int AheadBy,
        IReadOnlyList<GitHubCommitRefDto> Commits);

    private sealed record GitHubCommitRefDto(string Sha);

    private sealed record GitHubRefDto(GitHubRefObjectDto? Object);

    private sealed record GitHubRefObjectDto(string? Sha);

    private sealed record GitHubPullRequestStateDto(
        string HtmlUrl,
        string State,
        string? MergedAt,
        DateTimeOffset UpdatedAt,
        GitHubPullRequestHeadDto? Head);

    private sealed record GitHubPullRequestHeadDto(string? Sha);
}
