namespace Foundry.Modules.Improvement.Contracts;

/// <summary>
/// One suggestion as the Suggestions list shows it. <paramref name="TargetRepositoryId"/> is <see langword="null"/> when the
/// suggestion targets Foundry; <paramref name="StateReason"/> is the reason recorded when it entered its current state;
/// <paramref name="Sightings"/> counts only the sightings that brought new runs. <paramref name="Summary"/> is model-written
/// text that a client renders as text only. <paramref name="VettingFailure"/> is the last failure's category and reason,
/// set only while a suggestion in <c>vetting</c> has spent its attempt budget and waits for the operator's retry.
/// </summary>
public sealed record SuggestionSummary(
    Guid Id,
    string Title,
    string State,
    string StateReason,
    DateTimeOffset StateChangedAt,
    Guid? TargetRepositoryId,
    string TargetName,
    string Type,
    int Benefit,
    string Effort,
    string Confidence,
    int Sightings,
    bool ReRaised,
    DateTimeOffset CreatedAt,
    string Summary,
    SuggestionOrigin Origin,
    string? VettingFailure);
