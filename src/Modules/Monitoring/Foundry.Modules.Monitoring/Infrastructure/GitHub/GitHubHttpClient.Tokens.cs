using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Accounts;
using Foundry.Modules.Monitoring.Features.Polling;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

internal sealed partial class GitHubHttpClient
{
    private const string TokenExpirationHeader = "github-authentication-token-expiration";
    private const int MaxRepositoryPages = 5;
    private const int RepositoriesPerPage = 100;
    public async Task<Result<TokenValidationOutcome>> ValidateTokenAsync(
        Uri apiBaseUrl,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<TokenValidationOutcome>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        Uri requestUri = new(EnsureTrailingSlash(apiBaseUrl), "user");

        using HttpRequestMessage request = new(HttpMethod.Get, requestUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", ApiVersion);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Foundry", null));

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (response.StatusCode is HttpStatusCode.Unauthorized)
        {
            return Result<TokenValidationOutcome>.Ok(TokenValidationOutcome.AuthenticationFailed());
        }

        if (!response.IsSuccessStatusCode)
        {
            return Result<TokenValidationOutcome>.Fail(ErrorFromNonSuccess(response));
        }

        RecordRestHeadroom(response);

        string responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        GitHubUserDto? userDto = DeserializeUserDto(responseBody, apiBaseUrl, (int)response.StatusCode);

        if (userDto is null)
        {
            return Result<TokenValidationOutcome>.Ok(TokenValidationOutcome.IdentityUnresolved());
        }

        string? login = string.IsNullOrEmpty(userDto.Login) ? null : userDto.Login;

        if (login is null && !string.IsNullOrEmpty(userDto.Username))
        {
            return Result<TokenValidationOutcome>.Ok(TokenValidationOutcome.ProviderMismatch(ProviderTypes.GitLab));
        }

        if (login is null)
        {
            return Result<TokenValidationOutcome>.Ok(TokenValidationOutcome.IdentityUnresolved());
        }

        TokenExpiry tokenExpiry = ReadTokenExpiry(response, apiBaseUrl);

        // A fine-grained token's permissions are checked per repository by the probes, so nothing here
        // reads scopes.
        return GitHubTokenKind.WrongKindOf(token) is WrongTokenKind wrongKind
            ? Result<TokenValidationOutcome>.Ok(TokenValidationOutcome.TokenOfWrongKind(login, wrongKind, tokenExpiry))
            : Result<TokenValidationOutcome>.Ok(TokenValidationOutcome.Authenticated(login, tokenExpiry));
    }

    public async Task<Result<IReadOnlyList<ProviderRepository>>> ListRepositoriesAsync(
        Uri apiBaseUrl,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<IReadOnlyList<ProviderRepository>>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        List<ProviderRepository> repositories = [];

        for (int page = 1; page <= MaxRepositoryPages; page++)
        {
            string relativePath = $"user/repos?sort=full_name&per_page={RepositoriesPerPage}&page={page}";
            Uri requestUri = new(EnsureTrailingSlash(apiBaseUrl), relativePath);

            using HttpRequestMessage request = new(HttpMethod.Get, requestUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.Add("X-GitHub-Api-Version", ApiVersion);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Foundry", null));

            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return Result<IReadOnlyList<ProviderRepository>>.Fail(ErrorFromNonSuccess(response));
            }

            RecordRestHeadroom(response);

            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            List<GitHubRepositoryListItemDto>? dtos =
                JsonSerializer.Deserialize<List<GitHubRepositoryListItemDto>>(body, JsonOptions);

            List<GitHubRepositoryListItemDto> pageItems = dtos ?? [];
            foreach (GitHubRepositoryListItemDto dto in pageItems)
            {
                repositories.Add(new ProviderRepository(dto.FullName, dto.Private, dto.Permissions?.Push ?? false));
            }

            if (pageItems.Count < RepositoriesPerPage)
            {
                break;
            }
        }

        return Result<IReadOnlyList<ProviderRepository>>.Ok(repositories);
    }

    /// <summary>
    /// Maps the undocumented <c>github-authentication-token-expiration</c> header (observed as
    /// <c>2026-11-22 10:16:35 UTC</c>). A missing header is <see cref="TokenExpiry.Unavailable"/> rather than
    /// <see cref="TokenExpiry.Never"/>: GitHub omitting it has not been observed to mean "never expires".
    /// </summary>
    private TokenExpiry ReadTokenExpiry(HttpResponseMessage response, Uri apiBaseUrl)
    {
        if (!response.Headers.TryGetValues(TokenExpirationHeader, out IEnumerable<string>? values))
        {
            return new TokenExpiry.Unavailable();
        }

        if (DateTimeOffset.TryParseExact(
                values.FirstOrDefault(),
                "yyyy-MM-dd HH:mm:ss 'UTC'",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset expiresAt))
        {
            return new TokenExpiry.On(expiresAt);
        }

        logger.LogWarning(
            "GitHub token validation: the {Header} header is not a 'yyyy-MM-dd HH:mm:ss UTC' timestamp; expiry recorded as unavailable. Provider: github, Host: {Host}",
            TokenExpirationHeader,
            apiBaseUrl.Host);
        return new TokenExpiry.Unavailable();
    }

    private GitHubUserDto? DeserializeUserDto(string responseBody, Uri apiBaseUrl, int statusCode)
    {
        try
        {
            return JsonSerializer.Deserialize<GitHubUserDto>(responseBody, JsonOptions);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                ex,
                "GitHub token validation: failed to parse response body. Provider: github, Host: {Host}, Status: {StatusCode}",
                apiBaseUrl.Host,
                statusCode);
            return null;
        }
    }

    private sealed record GitHubUserDto(
        [property: JsonPropertyName("login")] string Login,
        [property: JsonPropertyName("username")] string? Username);

    private sealed record GitHubRepositoryListItemDto(
        string FullName,
        bool Private,
        GitHubRepositoryPermissionsDto? Permissions);
}
