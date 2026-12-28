using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Accounts.Tokens;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

internal sealed partial class GitHubHttpClient
{
    private const string AllZerosSha = "0000000000000000000000000000000000000000";

    // The rerun endpoint is scoped to {owner}/{repo}, and job id 1 resolves to no job there, so the Actions
    // write probe never re-runs anything: GitHub answers 404 with Actions write and 403 without it.
    private const int ActionsProbeJobId = 1;
    public async Task<Result<WritePermissionProbeResult>> ProbeContentsWriteAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<WritePermissionProbeResult>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        string probeName = $"foundry-probe-{Guid.NewGuid():N}";
        string relativePath = $"repos/{owner}/{repo}/git/refs";
        Uri requestUri = new(EnsureTrailingSlash(apiBaseUrl), relativePath);

        // The all-zeros SHA never resolves, so a token with write access gets 422 and no ref is created.
        string body = JsonSerializer.Serialize(
            new { @ref = $"refs/heads/{probeName}", sha = AllZerosSha },
            JsonOptions);

        using HttpRequestMessage request = new(HttpMethod.Post, requestUri);
        AddGitHubHeaders(request, token);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        RecordRestHeadroom(response);
        return ClassifyProbeResponse(response, WritePermission.Contents);
    }

    public async Task<Result<WritePermissionProbeResult>> ProbeIssuesWriteAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<WritePermissionProbeResult>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        string relativePath = $"repos/{owner}/{repo}/issues";
        Uri requestUri = new(EnsureTrailingSlash(apiBaseUrl), relativePath);

        using HttpRequestMessage request = new(HttpMethod.Post, requestUri);
        AddGitHubHeaders(request, token);
        request.Content = new StringContent("{}", Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        RecordRestHeadroom(response);
        return ClassifyProbeResponse(response, WritePermission.Issues);
    }

    public async Task<Result<WritePermissionProbeResult>> ProbePullRequestsWriteAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<WritePermissionProbeResult>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        string relativePath = $"repos/{owner}/{repo}/pulls";
        Uri requestUri = new(EnsureTrailingSlash(apiBaseUrl), relativePath);

        using HttpRequestMessage request = new(HttpMethod.Post, requestUri);
        AddGitHubHeaders(request, token);
        request.Content = new StringContent("{}", Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        RecordRestHeadroom(response);
        return ClassifyProbeResponse(response, WritePermission.PullRequests);
    }

    public async Task<Result<WritePermissionProbeResult>> ProbeAdministrationWriteAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<WritePermissionProbeResult>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        using HttpResponseMessage response = await SendEmptyPostAsync(apiBaseUrl, slug, "rulesets", token, cancellationToken);

        RecordRestHeadroom(response);

        // The plan offers no rulesets, so GitHub refuses before it checks the permission; the permission stays
        // unverified and a later rules write reports a real refusal.
        if (await IsPlanLimitAsync(response, cancellationToken))
        {
            return Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Granted());
        }

        return ClassifyStrictWriteProbeResponse(response, WritePermission.Administration);
    }

    public async Task<Result<WritePermissionProbeResult>> ProbeWebhooksWriteAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<WritePermissionProbeResult>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        using HttpResponseMessage response = await SendEmptyPostAsync(apiBaseUrl, slug, "hooks", token, cancellationToken);

        RecordRestHeadroom(response);
        return ClassifyStrictWriteProbeResponse(response, WritePermission.Webhooks);
    }

    public async Task<Result<WritePermissionProbeResult>> ProbeCommitStatusesReadAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<WritePermissionProbeResult>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        Result<string> defaultBranch = await GetDefaultBranchAsync(apiBaseUrl, slug, token, cancellationToken);
        if (defaultBranch is not Result<string>.Success { Value: string defaultBranchName })
        {
            return defaultBranch is Result<string>.Failure branchFailure
                ? Result<WritePermissionProbeResult>.Fail(branchFailure.Error)
                : throw new UnreachableException("Unhandled Result variant.");
        }

        string branch = Uri.EscapeDataString(defaultBranchName);
        using HttpResponseMessage response = await SendGetAsync(
            apiBaseUrl, slug, $"commits/{branch}/statuses?per_page=1", token, cancellationToken);

        RecordRestHeadroom(response);
        return ClassifyReadProbeResponse(response, WritePermission.CommitStatuses);
    }

    public async Task<Result<WritePermissionProbeResult>> ProbeActionsWriteAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<WritePermissionProbeResult>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        using HttpResponseMessage response = await SendEmptyPostAsync(
            apiBaseUrl, slug, $"actions/jobs/{ActionsProbeJobId}/rerun", token, cancellationToken);

        RecordRestHeadroom(response);
        return ClassifyActionsWriteProbeResponse(response);
    }

    /// <summary>
    /// Runs every probe the permission list names, in its order, and returns every permission the token
    /// lacks so the operator learns them all in one pass. Stops at the first indeterminate probe.
    /// </summary>
    public async Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        List<WritePermission> missing = [];
        foreach (WritePermission permission in TokenPermissions.GitHubProbes)
        {
            Result<WritePermissionProbeResult> result = await ProbeAsync(
                permission, apiBaseUrl, slug, token, cancellationToken);

            switch (result)
            {
                case Result<WritePermissionProbeResult>.Success { Value: WritePermissionProbeResult.Missing probeMissing }:
                    missing.AddRange(probeMissing.Permissions);
                    break;
                case Result<WritePermissionProbeResult>.Success:
                    break;
                default:
                    return result;
            }
        }

        return missing.Count == 0
            ? Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Granted())
            : Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Missing(missing));
    }

    private Task<Result<WritePermissionProbeResult>> ProbeAsync(
        WritePermission permission,
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken) =>
        permission switch
        {
            WritePermission.Contents => ProbeContentsWriteAsync(apiBaseUrl, slug, token, cancellationToken),
            WritePermission.Issues => ProbeIssuesWriteAsync(apiBaseUrl, slug, token, cancellationToken),
            WritePermission.PullRequests => ProbePullRequestsWriteAsync(apiBaseUrl, slug, token, cancellationToken),
            WritePermission.Administration => ProbeAdministrationWriteAsync(apiBaseUrl, slug, token, cancellationToken),
            WritePermission.Webhooks => ProbeWebhooksWriteAsync(apiBaseUrl, slug, token, cancellationToken),
            WritePermission.CommitStatuses => ProbeCommitStatusesReadAsync(apiBaseUrl, slug, token, cancellationToken),
            WritePermission.Actions => ProbeActionsWriteAsync(apiBaseUrl, slug, token, cancellationToken),
            _ => throw new UnreachableException($"No probe for {permission}."),
        };

    private async Task<HttpResponseMessage> SendEmptyPostAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string repositoryPath,
        string token,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, RepositoryUri(apiBaseUrl, slug, repositoryPath));
        AddGitHubHeaders(request, token);
        request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        return await httpClient.SendAsync(request, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendGetAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string repositoryPath,
        string token,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, RepositoryUri(apiBaseUrl, slug, repositoryPath));
        AddGitHubHeaders(request, token);
        return await httpClient.SendAsync(request, cancellationToken);
    }

    private static Uri RepositoryUri(Uri apiBaseUrl, RepositorySlug slug, string repositoryPath)
    {
        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        return new Uri(EnsureTrailingSlash(apiBaseUrl), $"repos/{owner}/{repo}/{repositoryPath}");
    }

    public async Task<Result<bool>> GetPushPermissionAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<bool>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        string relativePath = $"repos/{owner}/{repo}";
        Uri requestUri = new(EnsureTrailingSlash(apiBaseUrl), relativePath);

        using HttpRequestMessage request = new(HttpMethod.Get, requestUri);
        AddGitHubHeaders(request, token);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return Result<bool>.Fail(ErrorFromNonSuccess(response));
        }

        RecordRestHeadroom(response);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        GitHubRepoPermissionsResponseDto? dto =
            JsonSerializer.Deserialize<GitHubRepoPermissionsResponseDto>(body, JsonOptions);

        return Result<bool>.Ok(dto?.Permissions?.Push ?? false);
    }

    /// <summary>
    /// Tells whether the token itself reaches <paramref name="slug"/>, as opposed to the user behind it:
    /// a fine-grained token reads every public repository, but listing collaborators needs only
    /// <c>metadata=read</c> on a repository the token was granted, so GitHub answers 200 there and
    /// 403 (or 404) elsewhere.
    /// </summary>
    public async Task<Result<bool>> ReachesRepositoryAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<bool>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        using HttpResponseMessage response = await SendGetAsync(
            apiBaseUrl, slug, "collaborators?per_page=1", token, cancellationToken);

        return response.StatusCode switch
        {
            HttpStatusCode.OK => ReachedRecordingHeadroom(response),
            HttpStatusCode.NotFound => Result<bool>.Ok(false),
            HttpStatusCode.Forbidden when !IsRateLimited(response) => Result<bool>.Ok(false),
            _ => Result<bool>.Fail(ErrorFromNonSuccess(response)),
        };
    }

    private Result<bool> ReachedRecordingHeadroom(HttpResponseMessage response)
    {
        RecordRestHeadroom(response);
        return Result<bool>.Ok(true);
    }

    /// <summary>
    /// Classifies the Administration and Webhooks probes. Unlike <see cref="ClassifyProbeResponse"/> a 404
    /// is not read as granted: a server without the endpoint (GitHub Enterprise Server without rulesets)
    /// answers 404, and that must never make a repository eligible.
    /// </summary>
    private static Result<WritePermissionProbeResult> ClassifyStrictWriteProbeResponse(
        HttpResponseMessage response,
        WritePermission permission) =>
        response.StatusCode switch
        {
            HttpStatusCode.UnprocessableEntity => Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Granted()),
            _ => ClassifyRefusal(response, permission),
        };

    /// <summary>
    /// Classifies the Actions write probe. GitHub checks the token's Actions write permission before it looks
    /// the job up, so a 404 for the nonexistent job means granted and a 403 means missing.
    /// </summary>
    private static Result<WritePermissionProbeResult> ClassifyActionsWriteProbeResponse(HttpResponseMessage response) =>
        response.StatusCode switch
        {
            HttpStatusCode.NotFound => Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Granted()),
            _ => ClassifyRefusal(response, WritePermission.Actions),
        };

    private static Result<WritePermissionProbeResult> ClassifyReadProbeResponse(
        HttpResponseMessage response,
        WritePermission permission) =>
        response.StatusCode switch
        {
            HttpStatusCode.OK => Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Granted()),
            _ => ClassifyRefusal(response, permission),
        };

    private static Result<WritePermissionProbeResult> ClassifyRefusal(
        HttpResponseMessage response,
        WritePermission permission) =>
        response.StatusCode switch
        {
            HttpStatusCode.Forbidden when IsRateLimited(response) =>
                Result<WritePermissionProbeResult>.Fail(GitHubErrors.RateLimitExhausted),
            HttpStatusCode.Forbidden => Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Missing([permission])),
            _ => Result<WritePermissionProbeResult>.Fail(ErrorFromNonSuccess(response)),
        };

    private static Result<WritePermissionProbeResult> ClassifyProbeResponse(
        HttpResponseMessage response,
        WritePermission permission)
    {
        return response.StatusCode switch
        {
            // 422 means the token passed the permission check and only the deliberately invalid payload was refused.
            HttpStatusCode.UnprocessableEntity => Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Granted()),
            // 404 cannot confirm a denial, so the probe does not block; later operations surface the real error.
            HttpStatusCode.NotFound => Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Granted()),
            // A 403 carrying rate-limit headers is a transient exhaustion, not a permission denial.
            // Returning Fail here prevents the caller from recording a spurious Denied verdict.
            HttpStatusCode.Forbidden when IsRateLimited(response) =>
                Result<WritePermissionProbeResult>.Fail(GitHubErrors.RateLimitExhausted),
            HttpStatusCode.Forbidden => Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Missing([permission])),
            // Any other status — including 401 (token expired or revoked mid-probe) and any
            // unexpected 2xx (which would mean the probe actually created an object) — is
            // indeterminate and fails closed to preserve non-destructiveness and fail-closed
            // semantics. Never map these to Granted.
            _ => Result<WritePermissionProbeResult>.Fail(ErrorFromNonSuccess(response)),
        };
    }

    private sealed record GitHubRepoPermissionsResponseDto(GitHubRepositoryPermissionsDto? Permissions);
}
