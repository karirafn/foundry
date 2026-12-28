using System.Text.Json.Serialization;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Webhooks.Delivery;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

internal sealed partial class GitHubHttpClient
{
    private const string BotTypeName = "Bot";
    private const string LabeledEventTypeName = "LabeledEvent";
    private const string RenamedTitleEventTypeName = "RenamedTitleEvent";

    // editor and lastEditedAt cover the description; title edits are the renamed events.
    private const string IssueTextHistoryQuery = $$"""
        query IssueTextHistory($owner: String!, $name: String!, $number: Int!) {
          {{RateLimitSelection}}
          repository(owner: $owner, name: $name) {
            issue(number: $number) {
              author { __typename login }
              createdAt
              editor { __typename login }
              lastEditedAt
              timelineItems(last: 100, itemTypes: [LABELED_EVENT, RENAMED_TITLE_EVENT]) {
                nodes {
                  __typename
                  ... on LabeledEvent { actor { __typename login } createdAt label { name } }
                  ... on RenamedTitleEvent { actor { __typename login } createdAt }
                }
              }
            }
          }
        }
        """;

    /// <summary>
    /// Reads who last changed the issue's title or description and who last added the trigger label, in one GraphQL
    /// query. An actor of type <c>Bot</c> is a GitHub App; a missing actor is a deleted account.
    /// </summary>
    public async Task<Result<IssueTextHistory>> GetIssueTextHistoryAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        int issueNumber,
        string token,
        CancellationToken cancellationToken)
    {
        object variables = new { owner = slug.Owner, name = slug.Name, number = issueNumber };
        Result<IssueTextHistoryData> result = await ExecuteGraphQlAsync<IssueTextHistoryData>(
            apiBaseUrl, IssueTextHistoryQuery, variables, token, cancellationToken);

        if (result is not Result<IssueTextHistoryData>.Success success)
        {
            return Result<IssueTextHistory>.Fail(((Result<IssueTextHistoryData>.Failure)result).Error);
        }

        if (success.Value.Repository?.Issue is not { } issue)
        {
            return Result<IssueTextHistory>.Fail(GitHubErrors.ProviderError("GraphQL response named no issue."));
        }

        IReadOnlyList<IssueTimelineNode> timeline = issue.TimelineItems?.Nodes ?? [];
        List<TextEvent> changes = [new TextEvent(ActorOf(issue.Author), issue.CreatedAt)];

        if (issue.LastEditedAt is { } lastEditedAt)
        {
            changes.Add(new TextEvent(ActorOf(issue.Editor), lastEditedAt));
        }

        changes.AddRange(timeline
            .Where(node => node.TypeName == RenamedTitleEventTypeName && node.CreatedAt is not null)
            .Select(node => new TextEvent(ActorOf(node.Actor), node.CreatedAt!.Value)));

        TextEvent? latestLabel = timeline
            .Where(node => node.TypeName == LabeledEventTypeName
                && node.CreatedAt is not null
                && string.Equals(node.Label?.Name, WebhookRelevance.TriggerLabel, StringComparison.OrdinalIgnoreCase))
            .Select(node => new TextEvent(ActorOf(node.Actor), node.CreatedAt!.Value))
            .MaxBy(label => label.At);

        return Result<IssueTextHistory>.Ok(new IssueTextHistory(IssueTextHistory.Latest(changes), latestLabel));
    }

    private static TextActor ActorOf(IssueActor? actor) => actor switch
    {
        { TypeName: BotTypeName } => new TextActor.App(),
        { Login: { Length: > 0 } login } => new TextActor.Person(login),
        _ => new TextActor.Unknown(),
    };

    private sealed record IssueTextHistoryData(IssueTextHistoryRepository? Repository);

    private sealed record IssueTextHistoryRepository(IssueTextHistoryNode? Issue);

    private sealed record IssueTextHistoryNode(
        IssueActor? Author,
        DateTimeOffset CreatedAt,
        IssueActor? Editor,
        DateTimeOffset? LastEditedAt,
        IssueTimeline? TimelineItems);

    private sealed record IssueActor([property: JsonPropertyName("__typename")] string? TypeName, string? Login);

    private sealed record IssueTimeline(IReadOnlyList<IssueTimelineNode>? Nodes);

    private sealed record IssueTimelineNode(
        [property: JsonPropertyName("__typename")] string? TypeName,
        IssueActor? Actor,
        DateTimeOffset? CreatedAt,
        IssueTimelineLabel? Label);

    private sealed record IssueTimelineLabel(string? Name);
}
