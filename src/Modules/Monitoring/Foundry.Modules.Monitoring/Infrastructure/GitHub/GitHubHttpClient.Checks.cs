using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Accounts.Tokens;
using Foundry.Modules.Monitoring.Features.Polling;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

internal sealed partial class GitHubHttpClient
{
    internal const int MaxCheckSuitePages = 10;

    private const string CheckSuitesField = "checkSuites";

    // statusCheckRollup.state is the canonical verdict; contexts is fetched only to build the
    // failing-check list for Red. The two fields are in one query to avoid a second round-trip
    // for the common case. GitHub may occasionally perturb `state` when many context nodes are
    // fetched at once, but the spec says `state` is the rollup truth — classification is taken
    // from state, and contexts is enumerated only to populate FailingCheck names/urls.
    // checkSuites shows what the rollup cannot: a workflow run that has no check runs yet.
    private const string PrChecksQuery = $$"""
        query PrChecks($owner: String!, $name: String!, $pr: Int!, $suitesAfter: String) {
          {{RateLimitSelection}}
          repository(owner: $owner, name: $name) {
            pullRequest(number: $pr) {
              commits(last: 1) {
                nodes {
                  commit {
                    statusCheckRollup {
                      state
                      contexts(first: 100) {
                        nodes {
                          __typename
                          ... on CheckRun {
                            name
                            conclusion
                            detailsUrl
                          }
                          ... on StatusContext {
                            context
                            state
                            targetUrl
                          }
                        }
                      }
                    }
                    {{CheckSuitesField}}(first: 100, after: $suitesAfter) {
                      pageInfo { hasNextPage endCursor }
                      nodes {
                        status
                        conclusion
                        workflowRun { databaseId }
                      }
                    }
                  }
                }
              }
            }
          }
        }
        """;

    public async Task<Result<Checks>> GetChecksAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string pullRequestUrl,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<Checks>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        if (!TryParsePrNumber(pullRequestUrl, out int prNumber))
        {
            return Result<Checks>.Fail(GitHubErrors.InvalidPullRequestUrl);
        }

        string? suitesAfter = null;
        for (int page = 0; page < MaxCheckSuitePages; page++)
        {
            object variables = new { owner = slug.Owner, name = slug.Name, pr = prNumber, suitesAfter };

            // A token that may not read the suites still gets the rollup's verdict rather than none.
            Result<PrChecksData> dataResult = await ExecuteGraphQlAsync<PrChecksData>(
                apiBaseUrl,
                PrChecksQuery,
                variables,
                token,
                cancellationToken,
                ClassifyUnreadable,
                optionalField: CheckSuitesField);

            if (dataResult is not Result<PrChecksData>.Success dataSuccess)
            {
                Error error = ((Result<PrChecksData>.Failure)dataResult).Error;
                if (string.Equals(error.Code, "GitHub.Unreadable", StringComparison.Ordinal))
                {
                    return Result<Checks>.Ok(new Checks.Unreadable());
                }

                return Result<Checks>.Fail(error);
            }

            PrChecksCommit? commit = dataSuccess.Value.Repository?.PullRequest?.Commits?.Nodes is [{ } edge, ..]
                ? edge.Commit
                : null;
            Checks verdict = ToVerdict(commit);

            // Only these two verdicts can change with a suite on a later page.
            if (verdict is not (Checks.Green or Checks.NoneDetected)
                || commit?.CheckSuites?.PageInfo is not { HasNextPage: true, EndCursor: { } endCursor })
            {
                return Result<Checks>.Ok(verdict);
            }

            suitesAfter = endCursor;
        }

        // Suites are left unread, so an unfinished run among them cannot be ruled out.
        return Result<Checks>.Ok(new Checks.Pending());
    }

    private static Checks ToVerdict(PrChecksCommit? commit)
    {
        PrChecksStatusCheckRollup? rollup = commit?.StatusCheckRollup;
        bool hasUnfinishedWorkflowRun = (commit?.CheckSuites?.Nodes ?? [])
            .OfType<PrChecksSuite>()
            .Where(suite => suite.WorkflowRun is not null)
            .Any(suite => Checks.IsGitHubWorkflowRunUnfinished(suite.Status, suite.Conclusion));

        return Checks.FromGitHub(
            rollup?.State,
            BuildFailingChecks(rollup?.Contexts?.Nodes ?? []),
            hasUnfinishedWorkflowRun);
    }

    private static List<FailingCheck> BuildFailingChecks(
        IReadOnlyList<PrChecksContextUnionNode> contextNodes)
    {
        List<FailingCheck> failing = [];
        foreach (PrChecksContextUnionNode node in contextNodes)
        {
            if (string.Equals(node.Typename, "CheckRun", StringComparison.Ordinal)
                && Checks.IsGitHubCheckRunFailure(node.Conclusion))
            {
                failing.Add(new FailingCheck(
                    node.Name ?? string.Empty,
                    node.Conclusion ?? string.Empty,
                    node.DetailsUrl,
                    Checks.IsGitHubCheckRunInfrastructureFailure(node.Conclusion)));
            }
            else if (string.Equals(node.Typename, "StatusContext", StringComparison.Ordinal)
                && Checks.IsGitHubStatusContextFailure(node.State))
            {
                failing.Add(new FailingCheck(
                    node.Context ?? string.Empty,
                    node.State ?? string.Empty,
                    node.TargetUrl,
                    Checks.IsGitHubStatusContextInfrastructureFailure(node.State)));
            }
        }

        return failing;
    }

    // A 401, or a 403 that is not rate limiting, means the token cannot read the pull request: the caller reports
    // it as unreadable rather than as a failure.
    private static Error ClassifyUnreadable(HttpResponseMessage response) =>
        response.StatusCode is HttpStatusCode.Unauthorized
        || (response.StatusCode is HttpStatusCode.Forbidden && !IsRateLimited(response))
            ? GitHubErrors.Unreadable
            : ErrorFromNonSuccess(response);

    // GraphQL PrChecks query DTOs — deserialized with GraphQlJsonOptions (camelCase).
    private sealed record PrChecksData(PrChecksRepository? Repository);

    private sealed record PrChecksRepository(PrChecksPullRequest? PullRequest);

    private sealed record PrChecksPullRequest(PrChecksCommitConnection? Commits);

    private sealed record PrChecksCommitConnection(IReadOnlyList<PrChecksCommitEdge> Nodes);

    private sealed record PrChecksCommitEdge(PrChecksCommit? Commit);

    private sealed record PrChecksCommit(
        PrChecksStatusCheckRollup? StatusCheckRollup,
        PrChecksSuiteConnection? CheckSuites);

    private sealed record PrChecksSuiteConnection(
        PrChecksPageInfo? PageInfo,
        IReadOnlyList<PrChecksSuite?>? Nodes);

    private sealed record PrChecksPageInfo(bool HasNextPage, string? EndCursor);

    // WorkflowRun is null for a suite of any app other than GitHub Actions.
    private sealed record PrChecksSuite(string? Status, string? Conclusion, PrChecksWorkflowRun? WorkflowRun);

    private sealed record PrChecksWorkflowRun(long? DatabaseId);

    private sealed record PrChecksStatusCheckRollup(
        string? State,
        PrChecksContextConnection? Contexts);

    private sealed record PrChecksContextConnection(IReadOnlyList<PrChecksContextUnionNode> Nodes);

    // Unified DTO covering both CheckRun and StatusContext inline-fragment shapes.
    // The __typename field tells us which variant to use; all other fields are nullable.
    // CheckRun fields: name, conclusion, detailsUrl.
    // StatusContext fields: context (as name), state (as conclusion), targetUrl (as detailsUrl).
    private sealed record PrChecksContextUnionNode(
        [property: JsonPropertyName("__typename")] string? Typename,
        // CheckRun fields
        string? Name,
        string? Conclusion,
        string? DetailsUrl,
        // StatusContext fields
        string? Context,
        string? State,
        string? TargetUrl);
}
