using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>A figure's stable dotted id, the one-line definition stored beside its value, and which way it improves.</summary>
public sealed record WorkerMetricDefinition(string Id, string Definition, MetricDirection Direction = MetricDirection.None);
