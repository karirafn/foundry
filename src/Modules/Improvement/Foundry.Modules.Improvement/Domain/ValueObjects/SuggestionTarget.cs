using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>What a suggestion improves: Foundry itself, or one monitored repository.</summary>
internal sealed record SuggestionTarget
{
    private SuggestionTarget(MonitoredRepositoryId? repositoryId)
    {
        RepositoryId = repositoryId;
    }

    public static SuggestionTarget Foundry { get; } = new((MonitoredRepositoryId?)null);

    /// <summary>The targeted repository, or <see langword="null"/> when the target is Foundry.</summary>
    public MonitoredRepositoryId? RepositoryId { get; }

    public bool IsFoundry => RepositoryId is null;

    public static SuggestionTarget Repository(MonitoredRepositoryId repositoryId) => new(repositoryId);

    public static SuggestionTarget From(MonitoredRepositoryId? repositoryId) =>
        repositoryId is { } id ? Repository(id) : Foundry;

    /// <summary>
    /// Whether <paramref name="entry"/> may back a suggestion for this target: a repository target accepts only entries of
    /// no repository or of its own; Foundry accepts every entry.
    /// </summary>
    public bool Accepts(MetricEntry entry) =>
        RepositoryId is not { } own || entry.RepositoryId is not { } entryRepository || entryRepository == own;
}
