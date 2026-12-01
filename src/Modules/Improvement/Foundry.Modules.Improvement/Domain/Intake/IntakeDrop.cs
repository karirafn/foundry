using Foundry.Modules.Improvement.Domain.ValueObjects;

namespace Foundry.Modules.Improvement.Domain.Intake;

internal enum IntakeDropReason
{
    SchemaInvalid,
    UnknownEntry,
    BenefitBelowMinimum,
    OverLimit,
    ForeignRepositoryEntry,
    UnknownSuggestionId,
    EvidenceNotNewer,
    ReRaiseReasonMissing,
    WithdrawalRejected,
}

internal static class IntakeDropReasonTokens
{
    public static TokenTable<IntakeDropReason> Table { get; } = new(
        ("schema_invalid", IntakeDropReason.SchemaInvalid),
        ("unknown_entry", IntakeDropReason.UnknownEntry),
        ("benefit_below_minimum", IntakeDropReason.BenefitBelowMinimum),
        ("over_limit", IntakeDropReason.OverLimit),
        ("foreign_repository_entry", IntakeDropReason.ForeignRepositoryEntry),
        ("unknown_suggestion_id", IntakeDropReason.UnknownSuggestionId),
        ("evidence_not_newer", IntakeDropReason.EvidenceNotNewer),
        ("re_raise_reason_missing", IntakeDropReason.ReRaiseReasonMissing),
        ("withdrawal_rejected", IntakeDropReason.WithdrawalRejected));
}

/// <summary>
/// Something a verdict asked for that intake refused. <see cref="Subject"/> names it (<c>proposal 2</c>, <c>citation of
/// &lt;id&gt;</c>, <c>withdrawal of &lt;id&gt;</c>); <see cref="Detail"/> names the field, entry or state behind the refusal.
/// </summary>
internal sealed record IntakeDrop(IntakeDropReason Reason, string Subject, string Detail)
{
    public string ReasonToken => IntakeDropReasonTokens.Table.ToToken(Reason);
}
