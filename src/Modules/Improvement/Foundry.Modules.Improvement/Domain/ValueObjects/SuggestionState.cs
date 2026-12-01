namespace Foundry.Modules.Improvement.Domain.ValueObjects;

internal enum SuggestionState
{
    Open,
    Dismissed,
    IssueCreated,
    Merged,
    Measured,

    /// <summary>The filed issue was closed without a merge; it counts like a dismissal with the reason "issue closed".</summary>
    ClosedUnmerged,
    Withdrawn,
    Stale,
}

internal static class SuggestionStateTokens
{
    public static TokenTable<SuggestionState> Table { get; } = new(
        ("open", SuggestionState.Open),
        ("dismissed", SuggestionState.Dismissed),
        ("issue_created", SuggestionState.IssueCreated),
        ("merged", SuggestionState.Merged),
        ("measured", SuggestionState.Measured),
        ("closed_unmerged", SuggestionState.ClosedUnmerged),
        ("withdrawn", SuggestionState.Withdrawn),
        ("stale", SuggestionState.Stale));
}
