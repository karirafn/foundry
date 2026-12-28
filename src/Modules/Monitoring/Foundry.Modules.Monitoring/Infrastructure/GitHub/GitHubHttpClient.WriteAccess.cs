using System.Net;
using System.Text.Json;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

internal sealed partial class GitHubHttpClient
{
    /// <summary>
    /// Reads a repository's visibility (<c>GET /repos/{owner}/{repo}</c>, <c>visibility</c>). A value other than
    /// <c>private</c> or <c>internal</c> counts as public, so an unknown visibility applies the write-access rule.
    /// </summary>
    public async Task<Result<RepositoryVisibility>> GetRepositoryVisibilityAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<RepositoryVisibility>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);

        using HttpRequestMessage request = new(
            HttpMethod.Get, new Uri(EnsureTrailingSlash(apiBaseUrl), $"repos/{owner}/{repo}"));
        AddGitHubHeaders(request, token);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return Result<RepositoryVisibility>.Fail(WriteAccessLookupErrors.LookupFailed(
                WriteAccessLookupErrors.VisibilityLookup, ErrorFromNonSuccess(response)));
        }

        RecordRestHeadroom(response);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        GitHubRepositoryVisibilityDto? dto = JsonSerializer.Deserialize<GitHubRepositoryVisibilityDto>(body, JsonOptions);

        return Result<RepositoryVisibility>.Ok(dto switch
        {
            { Visibility: "private" } => RepositoryVisibility.Private,
            { Visibility: "internal" } => RepositoryVisibility.Internal,
            { Visibility: null, Private: true } => RepositoryVisibility.Private,
            _ => RepositoryVisibility.Public,
        });
    }

    /// <summary>
    /// Whether a login has write access (<c>GET /repos/{owner}/{repo}/collaborators/{username}/permission</c>
    /// answers <c>admin</c> or <c>write</c>; GitHub reports <c>maintain</c> as <c>write</c>). <c>read</c>,
    /// <c>none</c> and a 404 mean no write access.
    /// </summary>
    public async Task<Result<bool>> HasWriteAccessAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string login,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<bool>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        string username = Uri.EscapeDataString(login);

        using HttpRequestMessage request = new(
            HttpMethod.Get,
            new Uri(EnsureTrailingSlash(apiBaseUrl), $"repos/{owner}/{repo}/collaborators/{username}/permission"));
        AddGitHubHeaders(request, token);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (response.StatusCode is HttpStatusCode.NotFound)
        {
            return Result<bool>.Ok(false);
        }

        if (!response.IsSuccessStatusCode)
        {
            return Result<bool>.Fail(WriteAccessLookupErrors.LookupFailed(
                WriteAccessLookupErrors.PermissionLookup, ErrorFromNonSuccess(response)));
        }

        RecordRestHeadroom(response);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        GitHubCollaboratorPermissionDto? dto =
            JsonSerializer.Deserialize<GitHubCollaboratorPermissionDto>(body, JsonOptions);

        return Result<bool>.Ok(dto?.Permission is "admin" or "write");
    }

    private sealed record GitHubRepositoryVisibilityDto(string? Visibility, bool? Private);

    private sealed record GitHubCollaboratorPermissionDto(string? Permission);
}
