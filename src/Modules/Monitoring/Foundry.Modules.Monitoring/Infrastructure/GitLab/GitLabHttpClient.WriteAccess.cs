using System.Globalization;
using System.Net;
using System.Text.Json;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitLab;

internal sealed partial class GitLabHttpClient
{
    /// <summary>GitLab's Developer role, the lowest that can push to a project.</summary>
    private const int DeveloperAccessLevel = 30;

    private const string MemberReadHint =
        "A GitLab token for a public or internal project needs the permission Member: Read.";

    /// <summary>
    /// Reads a project's visibility (<c>GET /projects/:id</c>, <c>visibility</c>). A value other than
    /// <c>private</c> or <c>internal</c> counts as public, so an unknown visibility applies the write-access rule.
    /// </summary>
    public async Task<Result<RepositoryVisibility>> GetProjectVisibilityAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<RepositoryVisibility>.Fail(GitLabErrors.InvalidBaseUrl);
        }

        string encodedPath = Uri.EscapeDataString(slug.FullPath);

        using HttpRequestMessage request = new(
            HttpMethod.Get, new Uri(EnsureTrailingSlash(apiBaseUrl), $"projects/{encodedPath}"));
        AddCommonHeaders(request, token);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return Result<RepositoryVisibility>.Fail(WriteAccessLookupErrors.LookupFailed(
                WriteAccessLookupErrors.VisibilityLookup, ErrorFromNonSuccess(response)));
        }

        RecordRestHeadroom(response);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        GitLabProjectVisibilityDto? dto = JsonSerializer.Deserialize<GitLabProjectVisibilityDto>(body, JsonOptions);

        return Result<RepositoryVisibility>.Ok(dto?.Visibility switch
        {
            "private" => RepositoryVisibility.Private,
            "internal" => RepositoryVisibility.Internal,
            _ => RepositoryVisibility.Public,
        });
    }

    /// <summary>
    /// Whether a user has write access (<c>GET /projects/:id/members/all/:user_id</c>, inherited and invited
    /// memberships included, answers <c>access_level</c> 30 (Developer) or higher). A lower level and a 404 mean
    /// no write access.
    /// </summary>
    public async Task<Result<bool>> HasWriteAccessAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        long userId,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<bool>.Fail(GitLabErrors.InvalidBaseUrl);
        }

        string encodedPath = Uri.EscapeDataString(slug.FullPath);
        string relativePath = $"projects/{encodedPath}/members/all/{userId.ToString(CultureInfo.InvariantCulture)}";

        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(EnsureTrailingSlash(apiBaseUrl), relativePath));
        AddCommonHeaders(request, token);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (response.StatusCode is HttpStatusCode.NotFound)
        {
            return Result<bool>.Ok(false);
        }

        if (!response.IsSuccessStatusCode)
        {
            return Result<bool>.Fail(WriteAccessLookupErrors.LookupFailed(
                WriteAccessLookupErrors.PermissionLookup, ErrorFromNonSuccess(response), MemberReadHint));
        }

        RecordRestHeadroom(response);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        GitLabMemberDto? dto = JsonSerializer.Deserialize<GitLabMemberDto>(body, JsonOptions);

        return Result<bool>.Ok(dto?.AccessLevel >= DeveloperAccessLevel);
    }

    private sealed record GitLabProjectVisibilityDto(string? Visibility);

    private sealed record GitLabMemberDto(int? AccessLevel);
}
