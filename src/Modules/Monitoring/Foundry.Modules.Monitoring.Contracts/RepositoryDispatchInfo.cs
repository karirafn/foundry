namespace Foundry.Modules.Monitoring.Contracts;

/// <param name="Host">The repository's provider host (<c>MonitoredRepository.Host</c>), which a host pause holds.</param>
/// <param name="BranchRulesUnavailableOnPlan">Whether the repository's plan offers no branch rules, so its Checks Source
/// is Foundry (ADR 0146).</param>
public sealed record RepositoryDispatchInfo(
    string RepositorySlug,
    Uri CloneUrl,
    string? AccountToken,
    WorkerProvider Provider,
    string IssueApiUrlBase,
    string Host,
    bool BranchRulesUnavailableOnPlan = false);
