namespace Foundry.Modules.Workers.Contracts;

/// <summary>The run figures over one window, and the failure categories no failed run raised.</summary>
public sealed record WorkerRunMetrics(
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<WorkerMetric> Metrics,
    IReadOnlyList<WorkerNeverUsedTokens> NeverUsed);
