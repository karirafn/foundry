namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// What decides which dispatch pauses held a repository's issues: its provider <paramref name="Host"/>, which a host
/// pause holds, and whether it currently declares Package Sources, which the package-proxy pause holds.
/// </summary>
public sealed record RepositoryWaitFacts(
    MonitoredRepositoryId MonitoredRepositoryId,
    string Host,
    bool DeclaresPackageSources);
