namespace Foundry.Modules.Issues.Contracts;

/// <summary>The lifecycle figures over one window, and the declared states and causes no transition used.</summary>
public sealed record IssueLifecycleMetrics(
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<IssueMetric> Metrics,
    IReadOnlyList<IssueNeverUsedTokens> NeverUsed);
