namespace Foundry.Modules.Workers.Contracts;

/// <summary>A figure's stable dotted id and the one-line definition stored beside its value.</summary>
public sealed record WorkerMetricDefinition(string Id, string Definition);
