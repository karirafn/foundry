using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Issues.Contracts;

public sealed record ResolvedIssueFilter(
    MonitoredRepositoryId? RepositoryId,
    IReadOnlyCollection<string> States,
    string? Search,
    bool? Merged);
