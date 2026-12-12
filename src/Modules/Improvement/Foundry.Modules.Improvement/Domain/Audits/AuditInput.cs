namespace Foundry.Modules.Improvement.Domain.Audits;

/// <summary>
/// What an audit's retrospective reads besides the packet, fixed when the audit opened so a redelivered request reads
/// the same input and intake knows what the run was given. The JSON documents are handed to the run unchanged;
/// <see cref="FrictionJson"/> is <see langword="null"/> when no run in the packet's window reported friction, and in an
/// audit stored before friction notes were given;
/// <see cref="SuggestionIds"/> and <see cref="RepositoryIds"/> are the ids those documents list.
/// The source is <see cref="SourceRepositoryId"/>, or, when it is <see langword="null"/>,
/// <see cref="SourceUnavailableReason"/> says why the run has none.
/// </summary>
internal sealed record AuditInput(
    string SuggestionsJson,
    string RepositoriesJson,
    string? TrackRecordJson,
    string? FrictionJson,
    IReadOnlyList<Guid> SuggestionIds,
    IReadOnlyList<Guid> RepositoryIds,
    Guid? SourceRepositoryId,
    string? SourceUnavailableReason);
