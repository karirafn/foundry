namespace Foundry.Modules.Workers.Contracts;

/// <summary>The declared tokens no run in the figure's span raised.</summary>
/// <param name="DeclaredCount">How many tokens the code declares, the denominator of <see cref="Tokens"/>.</param>
public sealed record WorkerNeverUsedTokens(WorkerMetricDefinition Definition, IReadOnlyList<string> Tokens, int DeclaredCount);
