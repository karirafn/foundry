using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Improvement.Domain.Intake;

/// <summary>
/// What an improvement role's verdict asks of the Improvement module, as its parser produced it. The fields are still
/// unchecked: intake builds each through its value object and drops what fails.
/// </summary>
internal sealed record ImprovementVerdict(
    IReadOnlyList<SuggestionProposal> Proposals,
    IReadOnlyList<SuggestionCitation> Citations,
    IReadOnlyList<SuggestionWithdrawalRequest> Withdrawals);

/// <summary>
/// A new suggestion as the role proposed it. <see cref="TargetRepositoryId"/> is <see langword="null"/> for Foundry.
/// <see cref="RevertOf"/> names the merged or measured suggestion a revert proposal undoes. <see cref="Files"/> are the
/// repository paths the change touches, as the role named them.
/// </summary>
internal sealed record SuggestionProposal(
    MonitoredRepositoryId? TargetRepositoryId,
    string? Title,
    string? Summary,
    string? Change,
    IReadOnlyList<string>? AcceptanceCriteria,
    string? Type,
    int Benefit,
    string? Effort,
    string? Confidence,
    IReadOnlyList<string>? EntryIds,
    SuggestionId? RevertOf = null,
    IReadOnlyList<string>? Files = null);

/// <summary>
/// The role naming an existing suggestion again, with the entries that back it. <see cref="ReRaiseReason"/> is the one
/// sentence a citation of a closed suggestion must give for why its closing reason no longer holds.
/// </summary>
internal sealed record SuggestionCitation(Guid SuggestionId, IReadOnlyList<string> EntryIds, string? ReRaiseReason);

internal enum WithdrawalKind
{
    Resolved,
    Superseded,
    Implemented,
}

/// <summary>
/// A <c>retrospective</c> withdrawing an open suggestion: <see cref="WithdrawalKind.Resolved"/> cites entries,
/// <see cref="WithdrawalKind.Superseded"/> names the suggestion that replaces it, and
/// <see cref="WithdrawalKind.Implemented"/> carries the <see cref="Note"/> on what in the source implements it (Workers
/// has already checked its paths against the source commit).
/// </summary>
internal sealed record SuggestionWithdrawalRequest(
    Guid SuggestionId,
    WithdrawalKind Kind,
    IReadOnlyList<string> EntryIds,
    Guid? SupersededBy,
    string? Note = null);
