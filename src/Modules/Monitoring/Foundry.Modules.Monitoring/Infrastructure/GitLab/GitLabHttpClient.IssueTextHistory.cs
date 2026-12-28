using System.Globalization;
using System.Text.Json;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Webhooks.Delivery;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitLab;

internal sealed partial class GitLabHttpClient
{
    private const int LabelEventsPerPage = 100;
    private const int MaxLabelEventPages = 10;
    private const string LabelAddedAction = "add";

    /// <summary>
    /// The openings of the system notes GitLab writes for a change to an issue's title or description, from
    /// <c>SystemNotes::IssuablesService</c> (<c>change_description_note</c>, <c>change_title_note</c>,
    /// <c>change_task_status_note</c> for checklist items and task table items). The notes API exposes no action field,
    /// so the wording is the only way to tell them apart.
    /// </summary>
    internal static readonly IReadOnlyList<string> TextChangeNoteOpenings =
    [
        "changed the description",
        "changed title from",
        "marked the checklist item",
        "marked the task table item",
    ];

    /// <summary>
    /// Reads who last changed the issue's title or description and who last added the trigger label: the issue's
    /// author and <c>created_at</c> (<c>GET /projects/:id/issues/:issue_iid</c>), its system notes newest first
    /// (<c>.../notes?activity_filter=only_activity</c>) and its label events (<c>.../resource_label_events</c>). When
    /// the system notes run past the page limit without a text change, the change is unknown and is placed at the
    /// oldest note read, so only a label added after every note read can accept the text. When label events run past
    /// the page limit, no label is reported.
    /// </summary>
    public async Task<Result<IssueTextHistory>> GetIssueTextHistoryAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        int issueIid,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<IssueTextHistory>.Fail(GitLabErrors.InvalidBaseUrl);
        }

        string issuePath = $"projects/{Uri.EscapeDataString(slug.FullPath)}/issues/{issueIid.ToString(CultureInfo.InvariantCulture)}";

        Result<GitLabIssueAuthorshipDto> issueResult =
            await GetJsonAsync<GitLabIssueAuthorshipDto>(apiBaseUrl, issuePath, token, cancellationToken);

        if (issueResult is not Result<GitLabIssueAuthorshipDto>.Success issue)
        {
            return Result<IssueTextHistory>.Fail(((Result<GitLabIssueAuthorshipDto>.Failure)issueResult).Error);
        }

        Result<TextEvent> changeResult = await ReadLatestTextChangeAsync(
            apiBaseUrl, issuePath, new TextEvent(ActorOf(issue.Value.Author), issue.Value.CreatedAt), token, cancellationToken);

        if (changeResult is not Result<TextEvent>.Success change)
        {
            return Result<IssueTextHistory>.Fail(((Result<TextEvent>.Failure)changeResult).Error);
        }

        return await ReadTriggerLabelAsync(apiBaseUrl, issuePath, change.Value, token, cancellationToken);
    }

    internal static bool IsTextChangeNote(string body)
    {
        string text = new string([.. body.Where(character => character is not ('*' or '_' or '`' or '~'))]).TrimStart();
        return TextChangeNoteOpenings.Any(opening => text.StartsWith(opening, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<Result<TextEvent>> ReadLatestTextChangeAsync(
        Uri apiBaseUrl,
        string issuePath,
        TextEvent opening,
        string token,
        CancellationToken cancellationToken)
    {
        DateTimeOffset? oldestRead = null;

        for (int page = 1; page <= MaxIssueNotePages; page++)
        {
            string path = $"{issuePath}/notes?activity_filter=only_activity&sort=desc&order_by=created_at" +
                $"&per_page={IssueNotesPerPage}&page={page}";
            Result<List<GitLabNoteDto>> notesResult =
                await GetJsonAsync<List<GitLabNoteDto>>(apiBaseUrl, path, token, cancellationToken);

            if (notesResult is not Result<List<GitLabNoteDto>>.Success notes)
            {
                return Result<TextEvent>.Fail(((Result<List<GitLabNoteDto>>.Failure)notesResult).Error);
            }

            if (notes.Value.FirstOrDefault(note => note.System && IsTextChangeNote(note.Body)) is { } change)
            {
                return Result<TextEvent>.Ok(new TextEvent(ActorOf(change.Author), change.CreatedAt));
            }

            if (notes.Value.Count < IssueNotesPerPage)
            {
                return Result<TextEvent>.Ok(opening);
            }

            oldestRead = notes.Value.Min(note => note.CreatedAt);
        }

        return Result<TextEvent>.Ok(new TextEvent(new TextActor.Unknown(), oldestRead ?? opening.At));
    }

    private async Task<Result<IssueTextHistory>> ReadTriggerLabelAsync(
        Uri apiBaseUrl,
        string issuePath,
        TextEvent latestChange,
        string token,
        CancellationToken cancellationToken)
    {
        TextEvent? latest = null;

        for (int page = 1; page <= MaxLabelEventPages; page++)
        {
            string path = $"{issuePath}/resource_label_events?per_page={LabelEventsPerPage}&page={page}";
            Result<List<GitLabLabelEventDto>> eventsResult =
                await GetJsonAsync<List<GitLabLabelEventDto>>(apiBaseUrl, path, token, cancellationToken);

            if (eventsResult is not Result<List<GitLabLabelEventDto>>.Success events)
            {
                return Result<IssueTextHistory>.Fail(((Result<List<GitLabLabelEventDto>>.Failure)eventsResult).Error);
            }

            foreach (GitLabLabelEventDto labelEvent in events.Value.Where(IsTriggerLabelAdded))
            {
                if (latest is null || labelEvent.CreatedAt > latest.At)
                {
                    latest = new TextEvent(ActorOf(labelEvent.User), labelEvent.CreatedAt);
                }
            }

            if (events.Value.Count < LabelEventsPerPage)
            {
                return Result<IssueTextHistory>.Ok(new IssueTextHistory(latestChange, latest));
            }
        }

        // The newest events may lie past the page limit, so no label read here is known to be the latest.
        return Result<IssueTextHistory>.Ok(new IssueTextHistory(latestChange, LatestTriggerLabel: null));
    }

    private static bool IsTriggerLabelAdded(GitLabLabelEventDto labelEvent) =>
        string.Equals(labelEvent.Action, LabelAddedAction, StringComparison.Ordinal)
        && string.Equals(labelEvent.Label?.Name, WebhookRelevance.TriggerLabel, StringComparison.OrdinalIgnoreCase);

    private static TextActor ActorOf(GitLabAuthorDto? user) =>
        user?.Id is { } id
            ? new TextActor.Person(id.ToString(CultureInfo.InvariantCulture))
            : new TextActor.Unknown();

    private async Task<Result<T>> GetJsonAsync<T>(
        Uri apiBaseUrl,
        string relativePath,
        string token,
        CancellationToken cancellationToken)
        where T : class
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(EnsureTrailingSlash(apiBaseUrl), relativePath));
        AddCommonHeaders(request, token);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return Result<T>.Fail(ErrorFromNonSuccess(response));
        }

        RecordRestHeadroom(response);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        return JsonSerializer.Deserialize<T>(body, JsonOptions) is { } value
            ? Result<T>.Ok(value)
            : Result<T>.Fail(GitLabErrors.ProviderError($"GitLab answered {relativePath} with no content."));
    }

    private sealed record GitLabIssueAuthorshipDto(GitLabAuthorDto? Author, DateTimeOffset CreatedAt);

    private sealed record GitLabLabelEventDto(
        GitLabAuthorDto? User,
        DateTimeOffset CreatedAt,
        string? Action,
        GitLabLabelNameDto? Label);

    private sealed record GitLabLabelNameDto(string? Name);
}
