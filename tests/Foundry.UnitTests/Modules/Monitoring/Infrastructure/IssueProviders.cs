using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure;

/// <summary>
/// Builds the issue providers with every dependency fresh unless passed, so no cache or answer leaks between tests and
/// a new constructor parameter is added here once.
/// </summary>
internal static class IssueProviders
{
    private static readonly Uri GitHubBaseUrl = new("https://api.github.com");
    private static readonly Uri GitLabBaseUrl = new("https://gitlab.com/api/v4");

    public static GitHubIssueProvider CreateGitHub(
        HttpMessageHandler handler,
        string token = "ghp_token",
        Uri? baseUrl = null,
        TimeProvider? timeProvider = null,
        WriteAccessCommentFilter? writeAccessFilter = null,
        WriteAccessCache? writeAccessCache = null,
        ILogger<WriteAccessCommentFilter>? filterLogger = null,
        IProviderRateBudget? rateBudget = null) =>
        CreateGitHub(new HttpClient(handler), token, baseUrl, timeProvider, writeAccessFilter, writeAccessCache, filterLogger, rateBudget);

    public static GitHubIssueProvider CreateGitHub(
        HttpClient httpClient,
        string token = "ghp_token",
        Uri? baseUrl = null,
        TimeProvider? timeProvider = null,
        WriteAccessCommentFilter? writeAccessFilter = null,
        WriteAccessCache? writeAccessCache = null,
        ILogger<WriteAccessCommentFilter>? filterLogger = null,
        IProviderRateBudget? rateBudget = null)
    {
        TimeProvider clock = timeProvider ?? TimeProvider.System;
        WriteAccessCache cache = writeAccessCache ?? WriteAccessFilters.Cache();
        GitHubHttpClient gitHubHttpClient = new(
            httpClient,
            NullLogger<GitHubHttpClient>.Instance,
            new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
            rateBudget ?? new InMemoryProviderRateBudget(),
            clock);
        return new GitHubIssueProvider(
            gitHubHttpClient,
            new GitHubJobLogClient(httpClient),
            new ActionableFeedbackPolicy(clock),
            writeAccessFilter ?? WriteAccessFilters.Create(filterLogger, cache),
            WriteAccessFilters.CreateTextAcceptance(cache),
            token,
            baseUrl ?? GitHubBaseUrl);
    }

    public static GitLabIssueProvider CreateGitLab(
        HttpMessageHandler handler,
        string token = "glpat_token",
        Uri? baseUrl = null,
        TimeProvider? timeProvider = null,
        WriteAccessCommentFilter? writeAccessFilter = null,
        WriteAccessCache? writeAccessCache = null,
        ILogger<WriteAccessCommentFilter>? filterLogger = null,
        IProviderRateBudget? rateBudget = null) =>
        CreateGitLab(new HttpClient(handler), token, baseUrl, timeProvider, writeAccessFilter, writeAccessCache, filterLogger, rateBudget);

    public static GitLabIssueProvider CreateGitLab(
        HttpClient httpClient,
        string token = "glpat_token",
        Uri? baseUrl = null,
        TimeProvider? timeProvider = null,
        WriteAccessCommentFilter? writeAccessFilter = null,
        WriteAccessCache? writeAccessCache = null,
        ILogger<WriteAccessCommentFilter>? filterLogger = null,
        IProviderRateBudget? rateBudget = null)
    {
        TimeProvider clock = timeProvider ?? TimeProvider.System;
        WriteAccessCache cache = writeAccessCache ?? WriteAccessFilters.Cache();
        GitLabHttpClient gitLabHttpClient = new(
            httpClient,
            NullLogger<GitLabHttpClient>.Instance,
            new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
            rateBudget ?? new InMemoryProviderRateBudget(),
            clock);
        return new GitLabIssueProvider(
            gitLabHttpClient,
            new ActionableFeedbackPolicy(clock),
            writeAccessFilter ?? WriteAccessFilters.Create(filterLogger, cache),
            WriteAccessFilters.CreateTextAcceptance(cache),
            token,
            baseUrl ?? GitLabBaseUrl);
    }
}
