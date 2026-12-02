using Foundry.Shared;

namespace Foundry.Modules.Issues.Contracts;

/// <summary>A figure's stable dotted id, the one-line definition stored beside its value, and which way it improves.</summary>
public sealed record IssueMetricDefinition(string Id, string Definition, MetricDirection Direction = MetricDirection.None);
