using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>
/// A Worker Slot was given to the retrospective for <paramref name="AuditId"/>: its run exists and is preparing.
/// </summary>
public sealed record RetrospectiveRunClaimed(
    Guid AuditId,
    WorkerRunId WorkerRunId,
    DateTimeOffset ClaimedAt) : IIntegrationEvent;

/// <summary>
/// The retrospective for <paramref name="AuditId"/> started its container. <paramref name="Commit"/> is the Foundry
/// commit whose source the run reads; <see langword="null"/> when it reads the packet only, and then
/// <paramref name="SourceUnavailableReason"/> says why.
/// </summary>
public sealed record RetrospectiveRunStarted(
    Guid AuditId,
    WorkerRunId WorkerRunId,
    string? Commit,
    string? SourceUnavailableReason,
    DateTimeOffset StartedAt) : IIntegrationEvent;

/// <summary>
/// A retrospective run exited 0 with a schema-valid verdict. The run has no issue, so no issue event is published.
/// <paramref name="DroppedByPathCheck"/> counts the suggestions and withdrawals Workers dropped because they named a path
/// that is not in the source commit's tree or named files when the run read no source, or, for a suggestion, named files
/// for a repository target.
/// </summary>
public sealed record RetrospectiveRunCompleted(
    Guid AuditId,
    WorkerRunId WorkerRunId,
    string? Commit,
    string Summary,
    IReadOnlyList<RetrospectiveFriction> Friction,
    IReadOnlyList<RetrospectiveSuggestion> Suggestions,
    IReadOnlyList<RetrospectiveSighting> Sightings,
    IReadOnlyList<RetrospectiveWithdrawal> Withdrawals,
    IReadOnlyList<RetrospectiveSuggestion> Reverts,
    int DroppedByPathCheck,
    DateTimeOffset CompletedAt) : IIntegrationEvent;

/// <summary>
/// A retrospective run failed. Published instead of <c>WorkerRunFailed</c>, which names an issue.
/// <paramref name="Category"/> is the failure's category token.
/// </summary>
public sealed record RetrospectiveRunFailed(
    Guid AuditId,
    WorkerRunId WorkerRunId,
    string Category,
    string Reason,
    DateTimeOffset FailedAt) : IIntegrationEvent;

/// <summary>One friction item, as its category token and note.</summary>
public sealed record RetrospectiveFriction(string Category, string Note);

/// <summary>
/// A new suggestion or a revert proposal as the role returned it; the Improvement intake checks it.
/// <paramref name="Target"/> is <c>foundry</c> or a monitored repository id. <paramref name="RevertOf"/> names the merged
/// suggestion a revert proposal undoes, and is <see langword="null"/> for a new suggestion.
/// </summary>
public sealed record RetrospectiveSuggestion(
    string Target,
    string Title,
    string Summary,
    string Change,
    IReadOnlyList<string> AcceptanceCriteria,
    string Type,
    int Benefit,
    string Effort,
    string Confidence,
    IReadOnlyList<string> Evidence,
    IReadOnlyList<string> Files,
    string? RevertOf);

/// <summary>The role naming an existing suggestion again.</summary>
public sealed record RetrospectiveSighting(string SuggestionId, IReadOnlyList<string> Evidence, string? ReRaiseReason);

/// <summary>
/// The role withdrawing an open suggestion: <paramref name="Kind"/> is <c>resolved</c>, <c>superseded</c> or
/// <c>implemented</c>. An <c>implemented</c> withdrawal names <paramref name="Files"/> in the source commit, already
/// checked by Workers, and a <paramref name="Note"/> on what in them implements the suggestion; the other kinds carry
/// neither. <paramref name="Files"/> is <see langword="null"/> in an event stored before it existed.
/// </summary>
public sealed record RetrospectiveWithdrawal(
    string SuggestionId,
    string Kind,
    IReadOnlyList<string> Evidence,
    string? SupersededBy,
    IReadOnlyList<string> Files,
    string? Note);
