namespace Foundry.Modules.Improvement.Contracts.Queries;

public interface IPostmortemSuggestionQueries
{
    /// <summary>
    /// The suggestions a postmortem of an issue in <paramref name="monitoredRepositoryId"/> is given: those whose target is
    /// that repository or Foundry, open, in vetting, filed, merged, dismissed or closed unmerged, trimmed to the postmortem's byte budget.
    /// Open entries come first, highest ranked first, then filed and merged ones, then closed ones, newest first.
    /// </summary>
    Task<IReadOnlyList<PostmortemSuggestionEntry>> GetPostmortemSuggestionsAsync(
        Guid monitoredRepositoryId,
        CancellationToken cancellationToken);
}

/// <summary>One suggestion a postmortem is given. <see cref="State"/> is its state's wire token.</summary>
public abstract record PostmortemSuggestionEntry(Guid SuggestionId, string State, string Title)
{
    /// <summary>An <c>open</c>, <c>vetting</c>, filed (<c>issue_created</c>) or <c>merged</c> suggestion, shown with its summary.</summary>
    public sealed record Active(Guid SuggestionId, string State, string Title, string Summary)
        : PostmortemSuggestionEntry(SuggestionId, State, Title);

    /// <summary>A <c>dismissed</c> or <c>closed_unmerged</c> suggestion, shown with the reason it was closed.</summary>
    public sealed record Closed(Guid SuggestionId, string State, string Title, string Reason)
        : PostmortemSuggestionEntry(SuggestionId, State, Title);
}
