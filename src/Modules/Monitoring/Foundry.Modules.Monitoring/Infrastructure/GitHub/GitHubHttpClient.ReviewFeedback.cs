using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Accounts.Tokens;
using Foundry.Modules.Monitoring.Features.Polling;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

internal sealed partial class GitHubHttpClient
{
    private const string PrReviewFeedbackQuery = $$"""
        query PrReviewFeedback($owner: String!, $name: String!, $number: Int!) {
          {{RateLimitSelection}}
          repository(owner: $owner, name: $name) {
            pullRequest(number: $number) {
              comments(first: 100) {
                nodes {
                  databaseId
                  body
                  createdAt
                  author { login __typename }
                }
              }
              reviewThreads(first: 100) {
                nodes {
                  isResolved
                  comments(first: 100) {
                    nodes {
                      databaseId
                      body
                      path
                      line
                      originalLine
                      createdAt
                      author { login __typename }
                      pullRequestReview { databaseId }
                    }
                  }
                }
              }
              reviews(first: 50) {
                nodes {
                  databaseId
                  body
                  submittedAt
                  author { login __typename }
                }
              }
            }
          }
        }
        """;

    public async Task<Result<IReadOnlyList<ProviderComment>>> GetPullRequestReviewFeedbackAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string pullRequestUrl,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<IReadOnlyList<ProviderComment>>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        if (!TryParsePrNumber(pullRequestUrl, out int prNumber))
        {
            return Result<IReadOnlyList<ProviderComment>>.Fail(GitHubErrors.InvalidPullRequestUrl);
        }

        object variables = new { owner = slug.Owner, name = slug.Name, number = prNumber };
        Result<PrReviewFeedbackData> dataResult = await ExecuteGraphQlAsync<PrReviewFeedbackData>(
            apiBaseUrl, PrReviewFeedbackQuery, variables, token, cancellationToken);

        if (dataResult is not Result<PrReviewFeedbackData>.Success dataSuccess)
        {
            Error error = ((Result<PrReviewFeedbackData>.Failure)dataResult).Error;
            return Result<IReadOnlyList<ProviderComment>>.Fail(error);
        }

        PrReviewFeedbackPullRequest? pullRequest = dataSuccess.Value.Repository?.PullRequest;
        List<ProviderComment> providerComments = [];

        // Review-thread (inline) comments are processed first so their richer context
        // (FilePath, Line) wins when the same comment also appears in the top-level
        // conversation surface. The de-dup key uses the stable databaseId when available;
        // it falls back to (Body, CreatedAt, AuthorLogin) for nodes that omit the id.
        HashSet<long> deduplicatedIds = [];
        HashSet<(string Body, DateTimeOffset CreatedAt, string AuthorLogin)> deduplicatedKeys = [];

        IReadOnlyList<GraphQlReviewThreadNode> reviewThreadNodes =
            pullRequest?.ReviewThreads?.Nodes ?? [];

        foreach (GraphQlReviewThreadNode thread in reviewThreadNodes)
        {
            bool threadResolved = thread.IsResolved;
            IReadOnlyList<GraphQlReviewThreadCommentNode> threadComments =
                thread.Comments?.Nodes ?? [];

            foreach (GraphQlReviewThreadCommentNode comment in threadComments)
            {
                string authorLogin = comment.Author?.Login ?? string.Empty;
                bool authorIsBot = string.Equals(comment.Author?.Typename, "Bot", StringComparison.Ordinal);
                int? line = comment.Line ?? comment.OriginalLine;
                string? sanitizedPath = SanitizeFilePath(comment.Path);

                if (comment.DatabaseId.HasValue)
                {
                    if (!deduplicatedIds.Add(comment.DatabaseId.Value))
                    {
                        continue;
                    }

                    // Seed the content-key set so a later conversation-surface copy with a null
                    // databaseId (which falls through to the key-based branch) is still de-duped.
                    deduplicatedKeys.Add((comment.Body, comment.CreatedAt, authorLogin));
                }
                else if (!deduplicatedKeys.Add((comment.Body, comment.CreatedAt, authorLogin)))
                {
                    continue;
                }

                providerComments.Add(new ProviderComment(
                    Id: ProviderCommentId.FromProvider(comment.DatabaseId),
                    Body: comment.Body,
                    AuthorLogin: authorLogin,
                    AuthorIsBot: authorIsBot,
                    IsSystem: false,
                    CreatedAt: comment.CreatedAt,
                    FilePath: sanitizedPath,
                    Line: line,
                    Origin: CommentOrigin.ReviewThread,
                    ThreadResolved: threadResolved,
                    ReviewId: ProviderCommentId.FromProvider(comment.PullRequestReview?.DatabaseId)));
            }
        }

        IReadOnlyList<GraphQlConversationCommentNode> conversationNodes =
            pullRequest?.Comments?.Nodes ?? [];

        foreach (GraphQlConversationCommentNode node in conversationNodes)
        {
            string authorLogin = node.Author?.Login ?? string.Empty;
            bool authorIsBot = string.Equals(node.Author?.Typename, "Bot", StringComparison.Ordinal);

            // Skip the conversation-surface copy when the inline copy (with FilePath/Line) was
            // already collected from reviewThreads. The id-based check is authoritative; the
            // key-based check is the fallback for nodes without a databaseId.
            if (node.DatabaseId.HasValue)
            {
                if (!deduplicatedIds.Add(node.DatabaseId.Value))
                {
                    continue;
                }

                // Seed the content-key set so a later null-databaseId copy of this comment
                // (on any remaining surface) is still de-duped by content key.
                deduplicatedKeys.Add((node.Body, node.CreatedAt, authorLogin));
            }
            else if (!deduplicatedKeys.Add((node.Body, node.CreatedAt, authorLogin)))
            {
                continue;
            }

            providerComments.Add(new ProviderComment(
                Id: ProviderCommentId.FromProvider(node.DatabaseId),
                Body: node.Body,
                AuthorLogin: authorLogin,
                AuthorIsBot: authorIsBot,
                IsSystem: false,
                CreatedAt: node.CreatedAt,
                FilePath: null,
                Line: null,
                Origin: CommentOrigin.Conversation,
                ThreadResolved: false));
        }

        IReadOnlyList<GraphQlReviewNode> reviewNodes =
            pullRequest?.Reviews?.Nodes ?? [];

        foreach (GraphQlReviewNode review in reviewNodes)
        {
            if (string.IsNullOrWhiteSpace(review.Body) || review.SubmittedAt is null)
            {
                continue;
            }

            string authorLogin = review.Author?.Login ?? string.Empty;
            bool authorIsBot = string.Equals(review.Author?.Typename, "Bot", StringComparison.Ordinal);

            providerComments.Add(new ProviderComment(
                Id: ProviderCommentId.FromProvider(review.DatabaseId),
                Body: review.Body,
                AuthorLogin: authorLogin,
                AuthorIsBot: authorIsBot,
                IsSystem: false,
                CreatedAt: review.SubmittedAt.Value,
                FilePath: null,
                Line: null,
                Origin: CommentOrigin.ReviewSummary,
                ThreadResolved: false,
                ReviewId: ProviderCommentId.FromProvider(review.DatabaseId)));
        }

        return Result<IReadOnlyList<ProviderComment>>.Ok(providerComments);
    }

    private static string? SanitizeFilePath(string? path)
    {
        if (path is null)
        {
            return null;
        }

        if (path.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        if (path.StartsWith('/') || path.Contains(':', StringComparison.Ordinal))
        {
            return null;
        }

        return path;
    }

    // GraphQL PrReviewFeedback query DTOs — deserialized with GraphQlJsonOptions (camelCase).
    private sealed record PrReviewFeedbackData(PrReviewFeedbackRepository? Repository);

    private sealed record PrReviewFeedbackRepository(PrReviewFeedbackPullRequest? PullRequest);

    private sealed record PrReviewFeedbackPullRequest(
        GraphQlConversationCommentConnection? Comments,
        GraphQlReviewThreadConnection? ReviewThreads,
        GraphQlReviewConnection? Reviews);

    private sealed record GraphQlConversationCommentConnection(IReadOnlyList<GraphQlConversationCommentNode> Nodes);

    private sealed record GraphQlConversationCommentNode(
        long? DatabaseId,
        string Body,
        DateTimeOffset CreatedAt,
        GraphQlCommentAuthor? Author);

    private sealed record GraphQlCommentAuthor(
        string? Login,
        [property: JsonPropertyName("__typename")] string? Typename);

    private sealed record GraphQlReviewThreadConnection(IReadOnlyList<GraphQlReviewThreadNode> Nodes);

    private sealed record GraphQlReviewThreadNode(
        bool IsResolved,
        GraphQlReviewThreadCommentConnection? Comments);

    private sealed record GraphQlReviewThreadCommentConnection(IReadOnlyList<GraphQlReviewThreadCommentNode> Nodes);

    private sealed record GraphQlReviewThreadCommentNode(
        long? DatabaseId,
        string Body,
        string? Path,
        int? Line,
        int? OriginalLine,
        DateTimeOffset CreatedAt,
        GraphQlCommentAuthor? Author,
        GraphQlReviewReference? PullRequestReview);

    private sealed record GraphQlReviewReference(long? DatabaseId);

    private sealed record GraphQlReviewConnection(IReadOnlyList<GraphQlReviewNode> Nodes);

    private sealed record GraphQlReviewNode(
        long? DatabaseId,
        string? Body,
        DateTimeOffset? SubmittedAt,
        GraphQlCommentAuthor? Author);
}
