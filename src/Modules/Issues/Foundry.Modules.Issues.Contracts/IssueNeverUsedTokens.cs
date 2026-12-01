namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// The declared tokens no transition row used: lifecycle state tokens, or <c>state:cause</c> pairs because a cause token
/// such as <c>after_run</c> means a different thing on each state it is recorded for.
/// </summary>
/// <param name="DeclaredCount">How many tokens the code declares, the denominator of <see cref="Tokens"/>.</param>
public sealed record IssueNeverUsedTokens(IssueMetricDefinition Definition, IReadOnlyList<string> Tokens, int DeclaredCount);
