namespace Foundry.Modules.Improvement.Contracts;

/// <summary>
/// One stored text of a suggestion. <paramref name="VetterReason"/> and <paramref name="VettingRunId"/> are why and by which
/// vetting run the previous version was reworked into this one; both are <see langword="null"/> on round 0.
/// </summary>
public sealed record SuggestionVersionSummary(
    int Round,
    string Title,
    string Summary,
    string? VetterReason,
    Guid? VettingRunId,
    DateTimeOffset CreatedAt);
