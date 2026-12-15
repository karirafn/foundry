namespace Foundry.Modules.Improvement.Contracts.Queries;

public interface IVettingInputQueries
{
    /// <summary>
    /// What the vetting run for request <paramref name="vettingId"/> reads, as the suggestion stands now;
    /// <see langword="null"/> unless the suggestion exists, is in <c>vetting</c> and awaits that request.
    /// </summary>
    Task<VettingInput?> GetVettingInputAsync(Guid suggestionId, Guid vettingId, CancellationToken cancellationToken);
}

/// <summary>
/// What a vetting run reads. Each JSON document is written to the run's Hand-off volume unchanged.
/// <paramref name="SuggestionJson"/> holds the current version only, with the definition of each cited entry; no earlier
/// version or vetter reason is supplied, so each run judges the text afresh. <paramref name="DismissalsJson"/> holds the
/// suggestions a person dismissed and those whose filed issue closed unmerged, with their reasons, newest first; a
/// vetter's own dismissals are left out so one wrong dismissal never becomes a precedent.
/// <paramref name="TargetRepositoryId"/> is <see langword="null"/> when the suggestion targets Foundry.
/// </summary>
public sealed record VettingInput(
    Guid SuggestionId,
    Guid VettingId,
    int Round,
    Guid? TargetRepositoryId,
    string SuggestionJson,
    string DismissalsJson);
