using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Accounts.Tokens;
using Foundry.Modules.Monitoring.Features.Polling;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

internal sealed partial class GitHubHttpClient(
    HttpClient httpClient,
    ILogger<GitHubHttpClient> logger,
    DefaultBranchCache defaultBranchCache,
    IProviderRateBudget rateBudget,
    TimeProvider timeProvider) : IGitHubWriteProber
{
    private const string ApiVersion = "2026-03-10";
    private const int MaxBranchErrorBodyLength = 500;
    private const string Ellipsis = "...";

    // Selected by every query: GitHub returns it inside "data", and the budget store keeps only the last reading,
    // so a query selecting fewer fields would overwrite limit and resetAt with null.
    private const string RateLimitSelection = "rateLimit { cost remaining limit resetAt }";

    private const string PrStatusQuery = $$"""
        query PrStatus($owner: String!, $name: String!, $number: Int!) {
          {{RateLimitSelection}}
          repository(owner: $owner, name: $name) {
            pullRequest(number: $number) { id state merged headRefOid isDraft }
          }
        }
        """;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static readonly JsonSerializerOptions GraphQlJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    internal async Task<Result<TData>> ExecuteGraphQlAsync<TData>(
        Uri restBaseUrl,
        string query,
        object variables,
        string token,
        CancellationToken cancellationToken,
        Func<HttpResponseMessage, Error>? classifyNonSuccess = null,
        string? optionalField = null)
        where TData : class
    {
        if (restBaseUrl.Scheme is not "https")
        {
            return Result<TData>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        Uri graphQlEndpoint = DeriveGraphQlEndpoint(restBaseUrl);
        string requestBody = JsonSerializer.Serialize(new { query, variables }, GraphQlJsonOptions);

        using HttpRequestMessage request = new(HttpMethod.Post, graphQlEndpoint);
        AddGitHubHeaders(request, token);
        request.Content = new StringContent(requestBody, Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return Result<TData>.Fail((classifyNonSuccess ?? ErrorFromNonSuccess)(response));
        }

        string responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        GraphQlEnvelope? envelope = JsonSerializer.Deserialize<GraphQlEnvelope>(responseBody, GraphQlJsonOptions);

        // GitHub charges an errored query too and still reports its rateLimit block, so the reading is taken first.
        RecordGraphQlHeadroom(envelope?.Data);

        List<GraphQlError> errors = [.. envelope?.Errors ?? []];
        if (optionalField is not null && errors.RemoveAll(e => IsForbiddenWithin(e, optionalField)) > 0)
        {
            logger.LogWarning(
                "The GitHub token may not read {Field}, so the query's other fields are used without it.",
                optionalField);
        }

        if (errors.Count > 0)
        {
            bool hasRateLimit = errors.Any(
                e => string.Equals(e.Type, "RATE_LIMITED", StringComparison.OrdinalIgnoreCase));

            if (hasRateLimit)
            {
                return Result<TData>.Fail(GitHubErrors.RateLimitExhausted);
            }

            string rawMessage = string.Join("; ", errors.Select(e => e.Message));
            string safeMessage = TruncateWithEllipsis(RedactSecrets(rawMessage), MaxBranchErrorBodyLength);
            Error graphQlError = GitHubErrors.GraphQlError(safeMessage);
            bool onlyNotFound = errors.All(
                e => string.Equals(e.Type, "NOT_FOUND", StringComparison.OrdinalIgnoreCase));

            return Result<TData>.Fail(onlyNotFound ? graphQlError with { Kind = ErrorKind.NotFound } : graphQlError);
        }

        if (envelope?.Data is not { ValueKind: not JsonValueKind.Null } data
            || data.Deserialize<TData>(GraphQlJsonOptions) is not { } typedData)
        {
            return Result<TData>.Fail(
                GitHubErrors.ProviderError("GraphQL response contained neither data nor errors."));
        }

        return Result<TData>.Ok(typedData);
    }

    private static bool IsForbiddenWithin(GraphQlError error, string field) =>
        string.Equals(error.Type, "FORBIDDEN", StringComparison.OrdinalIgnoreCase)
        && (error.Path ?? []).Any(
            segment => segment.ValueKind is JsonValueKind.String && segment.ValueEquals(field));

    private void RecordGraphQlHeadroom(JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } dataObject
            || !dataObject.TryGetProperty("rateLimit", out JsonElement rateLimitElement)
            || rateLimitElement.ValueKind is not JsonValueKind.Object
            || rateLimitElement.Deserialize<GraphQlRateLimit>(GraphQlJsonOptions) is not { } rateLimit)
        {
            return;
        }

        logger.LogDebug(
            "GitHub GraphQL cost={Cost} remaining={Remaining}",
            rateLimit.Cost,
            rateLimit.Remaining);

        rateBudget.Record(
            ProviderBudgetKey.GitHubGraphQl,
            new RateBudgetReading(rateLimit.Remaining, rateLimit.Limit, rateLimit.ResetAt, timeProvider.GetUtcNow()));
    }

    private static Uri DeriveGraphQlEndpoint(Uri restBaseUrl)
    {
        // github.com: https://api.github.com → https://api.github.com/graphql
        if (string.Equals(restBaseUrl.Host, "api.github.com", StringComparison.OrdinalIgnoreCase))
        {
            return new Uri("https://api.github.com/graphql");
        }

        // GHES: https://<host>/api/v3/ → https://<host>/api/graphql
        string origin = $"{restBaseUrl.Scheme}://{restBaseUrl.Authority}";
        return new Uri($"{origin}/api/graphql");
    }

    private static void AddGitHubHeaders(HttpRequestMessage request, string token)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", ApiVersion);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Foundry", null));
    }

    private static Uri EnsureTrailingSlash(Uri uri)
    {
        string uriString = uri.ToString();
        return uriString.EndsWith('/') ? uri : new Uri(uriString + '/');
    }

    [GeneratedRegex(@"/pull/(\d+)(?:[/?#]|$)")]
    private static partial Regex PrNumberRegex();

    [GeneratedRegex(
        @"(?:glpat-|ghp_|github_pat_|gho_|sk-ant-)\S+",
        RegexOptions.None,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex KnownTokenPattern();

    // Mirrors SecretRedactor.HttpsUserinfoPattern — scoped here to GitHub response bodies
    // (no env-var pass needed in this context).
    [GeneratedRegex(
        @"https://[^@/\s]+@",
        RegexOptions.None,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex HttpsUserinfoPattern();

    private static bool TryParsePrNumber(string pullRequestUrl, out int prNumber)
    {
        Match match = PrNumberRegex().Match(pullRequestUrl);
        if (match.Success && int.TryParse(match.Groups[1].Value, out prNumber))
        {
            return true;
        }

        prNumber = 0;
        return false;
    }

    private void RecordRestHeadroom(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("X-RateLimit-Remaining", out IEnumerable<string>? remainingValues))
        {
            return;
        }

        if (!int.TryParse(remainingValues.FirstOrDefault(), out int remaining))
        {
            return;
        }

        int? limit = null;
        if (response.Headers.TryGetValues("X-RateLimit-Limit", out IEnumerable<string>? limitValues) &&
            int.TryParse(limitValues.FirstOrDefault(), out int parsedLimit))
        {
            limit = parsedLimit;
        }

        DateTimeOffset? resetAt = null;
        if (response.Headers.TryGetValues("X-RateLimit-Reset", out IEnumerable<string>? resetValues) &&
            long.TryParse(resetValues.FirstOrDefault(), out long epochSeconds))
        {
            resetAt = DateTimeOffset.FromUnixTimeSeconds(epochSeconds);
        }

        rateBudget.Record(
            ProviderBudgetKey.GitHubRest,
            new RateBudgetReading(remaining, limit, resetAt, timeProvider.GetUtcNow()));
    }

    private static bool IsRateLimited(HttpResponseMessage response)
    {
        // Primary rate limit: X-RateLimit-Remaining == 0.
        if (response.Headers.TryGetValues("X-RateLimit-Remaining", out IEnumerable<string>? remaining) &&
            remaining.FirstOrDefault() == "0")
        {
            return true;
        }

        // Secondary rate limit (abuse detection): Retry-After must be a positive integer (seconds).
        // GitHub's documented secondary-rate-limit always sends a positive integer; a zero, negative,
        // or non-numeric value (e.g. injected by a CDN on a genuine permission 403) is not a valid
        // rate-limit signal and must not misclassify a real permission denial.
        if (response.Headers.TryGetValues("Retry-After", out IEnumerable<string>? retryAfterValues) &&
            int.TryParse(retryAfterValues.FirstOrDefault(), out int retryAfterSeconds) &&
            retryAfterSeconds > 0)
        {
            return true;
        }

        return false;
    }

    // Scoped to GitHub response bodies — no env-var pass (irrelevant here).
    private static string RedactSecrets(string input)
    {
        string result = HttpsUserinfoPattern().Replace(input, "https://***@");
        return KnownTokenPattern().Replace(result, "***");
    }

    private static string TruncateWithEllipsis(string value, int maxLength) =>
        value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength), Ellipsis);

    private static Error ErrorFromNonSuccess(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.Forbidden && IsRateLimited(response))
        {
            return GitHubErrors.RateLimitExhausted;
        }

        int statusCode = (int)response.StatusCode;
        Error error = GitHubErrors.UnexpectedStatusCode(statusCode);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return error with { Kind = ErrorKind.NotFound };
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return error with { Kind = ErrorKind.Unauthorized };
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests || statusCode >= 500)
        {
            return error with { Kind = ErrorKind.Transient };
        }

        return error;
    }

    private static GitHubErrorBodyDto? DeserializeErrorBody(string body)
    {
        try
        {
            return JsonSerializer.Deserialize<GitHubErrorBodyDto>(body, JsonOptions);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private sealed record GitHubDependencyDto(
        int Number,
        string Title,
        string? State,
        GitHubRepositoryDto Repository);

    private sealed record GitHubRepositoryDto(string FullName);

    private sealed record GitHubRepositoryPermissionsDto(bool Push);

    private sealed record GitHubErrorBodyDto(string? Message);

    // GraphQL envelope records — deserialized with GraphQlJsonOptions (camelCase).
    // Data stays a JsonElement so its rateLimit block is read whatever shape the query's data record has.
    private sealed record GraphQlEnvelope(
        JsonElement? Data,
        IReadOnlyList<GraphQlError>? Errors);

    private sealed record GraphQlError(
        string Message,
        IReadOnlyList<GraphQlErrorLocation>? Locations,
        string? Type,
        IReadOnlyList<JsonElement>? Path);

    private sealed record GraphQlErrorLocation(int Line, int Column);

    private sealed record GraphQlRateLimit(int Cost, int Remaining, int? Limit, DateTimeOffset? ResetAt);

    // GraphQL PrStatus query DTOs — deserialized with GraphQlJsonOptions (camelCase).
    private sealed record PrStatusData(PrStatusRepository? Repository);

    private sealed record PrStatusRepository(GraphQlPullRequestStatus? PullRequest);

    private sealed record GraphQlPullRequestStatus(string? Id, string State, bool Merged, string? HeadRefOid, bool IsDraft);
}

internal sealed record BranchRules(bool RejectDirectPushes, bool RejectForcePushes, bool RejectDeletion)
{
    /// <summary>The repository's plan offers no branch rules, so none can be read or written.</summary>
    public static readonly BranchRules UnavailableOnPlan = new(false, false, false) { IsUnavailableOnPlan = true };

    public bool IsUnavailableOnPlan { get; private init; }
}

internal static class GitHubErrors
{
    public static readonly Error InvalidBaseUrl = new(
        "GitHub.InvalidBaseUrl",
        "The base URL must use the https scheme.");

    public static readonly Error RateLimitExhausted = new(
        "GitHub.RateLimitExhausted",
        "GitHub API rate limit exhausted. Wait before retrying.")
    {
        Kind = ErrorKind.Transient,
    };

    public static readonly Error InvalidPullRequestUrl = new(
        "GitHub.InvalidPullRequestUrl",
        "The pull request URL does not contain a valid PR number.");

    public static Error UnexpectedStatusCode(int statusCode) =>
        new("GitHub.UnexpectedStatusCode", $"GitHub API returned unexpected status code {statusCode}.");

    public static Error ProviderError(string message) =>
        new("GitHub.ProviderError", message);

    public const string GraphQlErrorCode = "GitHub.GraphQlError";

    public static Error GraphQlError(string message) =>
        new(GraphQlErrorCode, message);

    // Sentinel used internally by GetChecksAsync to signal 401/403 auth failure.
    // Never surfaced as a Result<T>.Fail to callers — mapped to Checks.Unreadable before returning.
    internal static readonly Error Unreadable = new(
        "GitHub.Unreadable",
        "GitHub returned 401 or 403 — check results could not be read.");
}
