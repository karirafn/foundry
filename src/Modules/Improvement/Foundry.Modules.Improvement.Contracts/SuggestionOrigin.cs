namespace Foundry.Modules.Improvement.Contracts;

/// <summary>
/// Where a suggestion came from: its earliest sighting. <paramref name="Role"/> is <c>retrospective</c> or
/// <c>postmortem</c>; <paramref name="WorkerRunId"/> is <see langword="null"/> for a sighting stored before run ids were
/// kept. <paramref name="IssueNumber"/> is the issue a <c>postmortem</c> run examined, <see langword="null"/> for any other
/// origin or when that issue no longer resolves.
/// </summary>
public sealed record SuggestionOrigin(string Role, DateTimeOffset At, Guid? WorkerRunId, int? IssueNumber);
