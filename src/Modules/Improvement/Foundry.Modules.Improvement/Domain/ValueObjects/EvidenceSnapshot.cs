using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>
/// A cited metric entry as it stood when a sighting cited it, kept on the sighting so the evidence outlives the
/// packet it came from. <see cref="RepositoryScoped"/> marks an entry from one repository cited for a Foundry-wide suggestion.
/// </summary>
internal sealed record EvidenceSnapshot(
    string EntryId,
    string Definition,
    decimal? Value,
    decimal? Denominator,
    IReadOnlyList<Guid> RunIds,
    MonitoredRepositoryId? RepositoryId,
    bool RepositoryScoped)
{
    public static EvidenceSnapshot Of(MetricEntry entry, SuggestionTarget target) =>
        new(
            entry.Id.Value,
            entry.Definition,
            entry.Value,
            entry.Denominator,
            entry.RunIds,
            entry.RepositoryId,
            RepositoryScoped: target.IsFoundry && entry.RepositoryId is not null);
}
