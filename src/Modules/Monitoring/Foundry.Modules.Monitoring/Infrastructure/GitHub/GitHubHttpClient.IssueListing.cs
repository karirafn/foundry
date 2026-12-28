using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Accounts.Tokens;
using Foundry.Modules.Monitoring.Features.Polling;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

internal sealed partial class GitHubHttpClient
{
    private const int MaxIssuePages = 20;
    private const int MaxBlockerPages = 20;
    private const string IssueListQuery = $$"""
        query IssueList($owner: String!, $name: String!, $issuesAfter: String) {
          {{RateLimitSelection}}
          repository(owner: $owner, name: $name) {
            defaultBranchRef { name }
            issues(
              first: 100
              after: $issuesAfter
              states: OPEN
              labels: ["foundry"]
              orderBy: { field: CREATED_AT, direction: ASC }
            ) {
              pageInfo { hasNextPage endCursor }
              nodes {
                number
                title
                url
                author { login }
                labels(first: 100) { nodes { name } }
                blockedBy(first: 50) {
                  totalCount
                  pageInfo { hasNextPage endCursor }
                  nodes {
                    number
                    state
                    repository { nameWithOwner }
                  }
                }
              }
            }
          }
        }
        """;

    private const string IssueStateQuery = $$"""
        query IssueState($owner: String!, $name: String!, $number: Int!) {
          {{RateLimitSelection}}
          repository(owner: $owner, name: $name) {
            issue(number: $number) { state }
          }
        }
        """;

    private const string BlockedByPageQuery = $$"""
        query BlockedByPage($owner: String!, $name: String!, $number: Int!, $blockedByAfter: String) {
          {{RateLimitSelection}}
          repository(owner: $owner, name: $name) {
            issue(number: $number) {
              blockedBy(first: 50, after: $blockedByAfter) {
                pageInfo { hasNextPage endCursor }
                nodes {
                  number
                  state
                  repository { nameWithOwner }
                }
              }
            }
          }
        }
        """;

    public async Task<Result<IssueListingWithDependencies>> GetIssuesWithDependenciesAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<IssueListingWithDependencies>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        string expectedFullName = $"{slug.Owner}/{slug.Name}";
        List<ProviderIssue> allIssues = [];
        Dictionary<int, IReadOnlyList<int>> blockedByMap = [];
        string? cursor = null;

        for (int page = 1; page <= MaxIssuePages; page++)
        {
            object variables = new { owner = slug.Owner, name = slug.Name, issuesAfter = cursor };
            Result<IssueListData> pageResult = await ExecuteGraphQlAsync<IssueListData>(
                apiBaseUrl, IssueListQuery, variables, token, cancellationToken);

            if (pageResult is not Result<IssueListData>.Success pageSuccess)
            {
                Error error = ((Result<IssueListData>.Failure)pageResult).Error;
                return Result<IssueListingWithDependencies>.Fail(error);
            }

            IssueListData data = pageSuccess.Value;
            GraphQlIssueConnection? connection = data.Repository?.Issues;
            IReadOnlyList<GraphQlIssueNode> nodes = connection?.Nodes ?? [];

            foreach (GraphQlIssueNode node in nodes)
            {
                IReadOnlyList<string> labels = node.Labels.Nodes
                    .Select(l => l.Name)
                    .ToList();

                allIssues.Add(new ProviderIssue(
                    Number: node.Number,
                    Title: node.Title,
                    Author: node.Author?.Login ?? string.Empty,
                    Url: node.Url,
                    Labels: labels,
                    IssueKindLabel: LabelClassifier.ClassifyKind(labels)));

                Result<IReadOnlyList<int>> blockersResult = await CollectBlockersAsync(
                    apiBaseUrl, slug, node, expectedFullName, token, cancellationToken);

                if (blockersResult is not Result<IReadOnlyList<int>>.Success blockersSuccess)
                {
                    Error error = ((Result<IReadOnlyList<int>>.Failure)blockersResult).Error;
                    return Result<IssueListingWithDependencies>.Fail(error);
                }

                IReadOnlyList<int> blockers = blockersSuccess.Value;
                if (blockers.Count > 0)
                {
                    blockedByMap[node.Number] = blockers;
                }
            }

            GraphQlPageInfo? pageInfo = connection?.PageInfo;
            bool hasNextPage = pageInfo?.HasNextPage ?? false;

            if (!hasNextPage)
            {
                IssueListing listing = new(allIssues, IsComplete: true);
                return Result<IssueListingWithDependencies>.Ok(
                    new IssueListingWithDependencies(listing, blockedByMap));
            }

            cursor = pageInfo?.EndCursor;
        }

        IssueListing cappedListing = new(allIssues, IsComplete: false);
        return Result<IssueListingWithDependencies>.Ok(
            new IssueListingWithDependencies(cappedListing, blockedByMap));
    }

    private async Task<Result<IReadOnlyList<int>>> CollectBlockersAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        GraphQlIssueNode node,
        string expectedFullName,
        string token,
        CancellationToken cancellationToken)
    {
        GraphQlBlockedByConnection? blockedByConnection = node.BlockedBy;
        List<GraphQlBlockerNode> allBlockerNodes = [.. (blockedByConnection?.Nodes ?? [])];

        if (blockedByConnection?.PageInfo.HasNextPage is true)
        {
            string? blockedByCursor = blockedByConnection.PageInfo.EndCursor;

            for (int bbPage = 1; bbPage <= MaxBlockerPages; bbPage++)
            {
                object bbVariables = new
                {
                    owner = slug.Owner,
                    name = slug.Name,
                    number = node.Number,
                    blockedByAfter = blockedByCursor,
                };

                Result<BlockedByPageData> bbResult = await ExecuteGraphQlAsync<BlockedByPageData>(
                    apiBaseUrl, BlockedByPageQuery, bbVariables, token, cancellationToken);

                if (bbResult is not Result<BlockedByPageData>.Success bbSuccess)
                {
                    Error error = ((Result<BlockedByPageData>.Failure)bbResult).Error;
                    return Result<IReadOnlyList<int>>.Fail(error);
                }

                GraphQlBlockedByConnection? bbConnection =
                    bbSuccess.Value.Repository?.Issue?.BlockedBy;

                allBlockerNodes.AddRange(bbConnection?.Nodes ?? []);

                if (bbConnection?.PageInfo.HasNextPage is not true)
                {
                    break;
                }

                if (bbPage == MaxBlockerPages)
                {
                    return Result<IReadOnlyList<int>>.Fail(
                        GitHubErrors.GraphQlError(
                            $"blockedBy pagination for issue #{node.Number} exceeded the {MaxBlockerPages}-page cap."));
                }

                blockedByCursor = bbConnection.PageInfo.EndCursor;
            }
        }

        List<int> blockers = allBlockerNodes
            .Where(b => string.Equals(
                b.Repository.NameWithOwner,
                expectedFullName,
                StringComparison.OrdinalIgnoreCase))
            .Where(b => !string.Equals(b.State, "CLOSED", StringComparison.OrdinalIgnoreCase))
            .Select(b => b.Number)
            .ToList();

        return Result<IReadOnlyList<int>>.Ok(blockers);
    }

    public async Task<Result<IReadOnlyList<int>>> GetDependenciesAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        int issueNumber,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<IReadOnlyList<int>>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        string relativePath = $"repos/{owner}/{repo}/issues/{issueNumber}/dependencies/blocked_by";
        Uri requestUri = new(EnsureTrailingSlash(apiBaseUrl), relativePath);

        using HttpRequestMessage request = new(HttpMethod.Get, requestUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", ApiVersion);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Foundry", null));

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return Result<IReadOnlyList<int>>.Fail(ErrorFromNonSuccess(response));
        }

        RecordRestHeadroom(response);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        List<GitHubDependencyDto>? dtos = JsonSerializer.Deserialize<List<GitHubDependencyDto>>(body, JsonOptions);

        string expectedFullName = $"{slug.Owner}/{slug.Name}";
        IReadOnlyList<int> issueNumbers = (dtos ?? [])
            .Where(dto => string.Equals(dto.Repository.FullName, expectedFullName, StringComparison.OrdinalIgnoreCase))
            .Where(dto => !string.Equals(dto.State, "closed", StringComparison.OrdinalIgnoreCase))
            .Select(dto => dto.Number)
            .ToList();

        return Result<IReadOnlyList<int>>.Ok(issueNumbers);
    }

    public async Task<Result<bool>> IsIssueClosedAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        int issueNumber,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<bool>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        object variables = new { owner = slug.Owner, name = slug.Name, number = issueNumber };
        Result<IssueStateData> dataResult = await ExecuteGraphQlAsync<IssueStateData>(
            apiBaseUrl, IssueStateQuery, variables, token, cancellationToken);

        if (dataResult is not Result<IssueStateData>.Success dataSuccess)
        {
            Error error = ((Result<IssueStateData>.Failure)dataResult).Error;
            return Result<bool>.Fail(error);
        }

        string? state = dataSuccess.Value.Repository?.Issue?.State;
        bool isClosed = string.Equals(state, "CLOSED", StringComparison.OrdinalIgnoreCase);
        return Result<bool>.Ok(isClosed);
    }

    // GraphQL issue-list DTOs — deserialized with GraphQlJsonOptions (camelCase).
    private sealed record IssueListData(GraphQlRepository? Repository);

    private sealed record GraphQlRepository(
        GraphQlRef? DefaultBranchRef,
        GraphQlIssueConnection? Issues);

    private sealed record GraphQlRef(string Name);

    private sealed record GraphQlIssueConnection(
        GraphQlPageInfo PageInfo,
        IReadOnlyList<GraphQlIssueNode> Nodes);

    private sealed record GraphQlPageInfo(bool HasNextPage, string? EndCursor);

    private sealed record GraphQlIssueNode(
        int Number,
        string Title,
        string Url,
        GraphQlAuthor? Author,
        GraphQlLabelConnection Labels,
        GraphQlBlockedByConnection? BlockedBy);

    private sealed record GraphQlAuthor(string? Login);

    private sealed record GraphQlLabelConnection(IReadOnlyList<GraphQlLabelNode> Nodes);

    private sealed record GraphQlLabelNode(string Name);

    private sealed record GraphQlBlockedByConnection(
        int TotalCount,
        GraphQlPageInfo PageInfo,
        IReadOnlyList<GraphQlBlockerNode> Nodes);

    private sealed record GraphQlBlockerNode(
        int Number,
        string State,
        GraphQlBlockerRepo Repository);

    private sealed record GraphQlBlockerRepo(string NameWithOwner);

    // GraphQL blockedBy follow-up page DTOs — deserialized with GraphQlJsonOptions (camelCase).
    private sealed record BlockedByPageData(GraphQlBlockedByPageRepository? Repository);

    private sealed record GraphQlBlockedByPageRepository(GraphQlBlockedByPageIssue? Issue);

    private sealed record GraphQlBlockedByPageIssue(GraphQlBlockedByConnection? BlockedBy);

    // GraphQL IssueState query DTOs — deserialized with GraphQlJsonOptions (camelCase).
    private sealed record IssueStateData(IssueStateRepository? Repository);

    private sealed record IssueStateRepository(IssueStateNode? Issue);

    private sealed record IssueStateNode(string State);
}
