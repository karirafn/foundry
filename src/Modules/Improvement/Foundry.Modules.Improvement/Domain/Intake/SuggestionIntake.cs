using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Intake;

/// <summary>
/// The facts intake checks a verdict against. <see cref="StoredSuggestions"/> holds every suggestion the role was given
/// that still exists, plus every open suggestion, so an uncited open suggestion can go stale.
/// </summary>
internal sealed record IntakeContext(
    ImprovementRole Role,
    Guid WorkerRunId,
    IReadOnlyList<MetricEntry> SuppliedEntries,
    IReadOnlySet<SuggestionId> GivenSuggestionIds,
    IReadOnlyCollection<Suggestion> StoredSuggestions,
    IReadOnlyDictionary<Guid, DateTimeOffset> RunEndTimes,
    DateTimeOffset At);

/// <summary>
/// The suggestions a verdict raised, to be stored, everything it asked for that was dropped, and how many of its citations
/// and withdrawals were kept.
/// </summary>
internal sealed record IntakeResult(
    IReadOnlyList<Suggestion> Raised,
    IReadOnlyList<IntakeDrop> Drops,
    int CitationsKept,
    int WithdrawalsKept);

/// <summary>
/// Turns an improvement role's verdict into suggestion changes. Code decides here what a verdict may do (ADR 0094):
/// every suggestion needs cited entries the role was given, new suggestions are cut by benefit and a per-run limit, a
/// citation counts only with new runs, and only a <c>retrospective</c> may withdraw. Stored suggestions change in place.
/// </summary>
internal static class SuggestionIntake
{
    public static IntakeResult TakeIn(ImprovementVerdict verdict, IntakeContext context)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        ArgumentNullException.ThrowIfNull(context);

        Run run = new(context);
        HashSet<SuggestionId> cited = run.TakeInCitations(verdict.Citations);
        int withdrawalsKept = run.TakeInWithdrawals(verdict.Withdrawals);
        List<Suggestion> raised = run.TakeInProposals(verdict.Proposals, verdict.Citations.Count);

        if (context.Role == ImprovementRole.Retrospective)
        {
            foreach (Suggestion suggestion in context.StoredSuggestions.Where(s => !cited.Contains(s.Id)))
            {
                suggestion.CountUncitedRetrospective(context.At, context.WorkerRunId);
            }
        }

        return new IntakeResult(raised, run.Drops, cited.Count, withdrawalsKept);
    }

    private sealed class Run(IntakeContext context)
    {
        private readonly Dictionary<string, MetricEntry> _entries = context.SuppliedEntries
            .GroupBy(e => e.Id.Value, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        private readonly Dictionary<SuggestionId, Suggestion> _given = context.StoredSuggestions
            .Where(s => context.GivenSuggestionIds.Contains(s.Id))
            .ToDictionary(s => s.Id);

        public List<IntakeDrop> Drops { get; } = [];

        public HashSet<SuggestionId> TakeInCitations(IReadOnlyList<SuggestionCitation> citations)
        {
            HashSet<SuggestionId> accepted = [];

            foreach (SuggestionCitation citation in citations)
            {
                string subject = $"citation of {citation.SuggestionId}";

                if (!_given.TryGetValue(SuggestionId.From(citation.SuggestionId), out Suggestion? suggestion))
                {
                    Drop(IntakeDropReason.UnknownSuggestionId, subject, citation.SuggestionId.ToString());
                    continue;
                }

                if (ResolveEvidence(citation.EntryIds, suggestion.Target, subject) is not { } evidence)
                {
                    continue;
                }

                SuggestionState stateBefore = suggestion.State;
                CitationOutcome outcome = suggestion.Cite(
                    context.Role,
                    context.WorkerRunId,
                    evidence,
                    citation.ReRaiseReason,
                    context.RunEndTimes,
                    context.At);

                switch (outcome)
                {
                    case CitationOutcome.EvidenceNotNewer:
                        Drop(IntakeDropReason.EvidenceNotNewer, subject, SuggestionStateTokens.Table.ToToken(stateBefore));
                        break;
                    case CitationOutcome.ReRaiseReasonMissing:
                        Drop(IntakeDropReason.ReRaiseReasonMissing, subject, SuggestionStateTokens.Table.ToToken(stateBefore));
                        break;
                    default:
                        accepted.Add(suggestion.Id);
                        break;
                }
            }

            return accepted;
        }

        public int TakeInWithdrawals(IReadOnlyList<SuggestionWithdrawalRequest> withdrawals)
        {
            int kept = 0;

            foreach (SuggestionWithdrawalRequest request in withdrawals)
            {
                string subject = $"withdrawal of {request.SuggestionId}";

                if (context.Role != ImprovementRole.Retrospective)
                {
                    Drop(IntakeDropReason.WithdrawalRejected, subject, ImprovementRoleTokens.Table.ToToken(context.Role));
                    continue;
                }

                if (!_given.TryGetValue(SuggestionId.From(request.SuggestionId), out Suggestion? suggestion))
                {
                    Drop(IntakeDropReason.UnknownSuggestionId, subject, request.SuggestionId.ToString());
                    continue;
                }

                if (BuildWithdrawal(request, suggestion, subject) is not { } withdrawal)
                {
                    continue;
                }

                if (!suggestion.Withdraw(withdrawal, context.At, context.WorkerRunId))
                {
                    Drop(IntakeDropReason.WithdrawalRejected, subject, WithdrawalRejectedDetail(suggestion));
                    continue;
                }

                kept++;
            }

            return kept;
        }

        public List<Suggestion> TakeInProposals(IReadOnlyList<SuggestionProposal> proposals, int citationCount)
        {
            List<Candidate> candidates = [];

            for (int index = 0; index < proposals.Count; index++)
            {
                string subject = $"proposal {index + 1}";

                Result<SuggestionDraft> parsed = SuggestionDraft.Parse(proposals[index]);

                if (parsed is Result<SuggestionDraft>.Failure invalid)
                {
                    Drop(IntakeDropReason.SchemaInvalid, subject, invalid.Error.Message);
                    continue;
                }

                SuggestionDraft draft = ((Result<SuggestionDraft>.Success)parsed).Value;

                // A revert undoes a change that shipped, so it must name a given suggestion that was merged.
                if (draft.RevertOf is { } revertOf
                    && (!_given.TryGetValue(revertOf, out Suggestion? reverted)
                        || reverted.State is not (SuggestionState.Merged or SuggestionState.Measured)))
                {
                    Drop(IntakeDropReason.UnknownSuggestionId, subject, revertOf.Value.ToString());
                    continue;
                }

                if (ResolveEvidence(draft.EntryIds.Select(id => id.Value), draft.Target, subject) is not { } evidence)
                {
                    continue;
                }

                if (draft.Benefit.Value < ImprovementThresholds.MinimumBenefit)
                {
                    Drop(IntakeDropReason.BenefitBelowMinimum, subject, $"benefit {draft.Benefit.Value}");
                    continue;
                }

                candidates.Add(new Candidate(index, subject, draft, evidence));
            }

            int limit = context.Role == ImprovementRole.Postmortem
                ? ImprovementThresholds.MaxNewPerPostmortem
                : ImprovementThresholds.MaxNewPerRetrospective;

            // A postmortem names one main cause: a sighting takes its one item, whatever becomes of the sighting.
            int room = context.Role == ImprovementRole.Postmortem ? Math.Max(0, limit - citationCount) : limit;

            List<Candidate> ordered = [.. candidates
                .OrderByDescending(c => c.Draft.Benefit.Value)
                .ThenByDescending(c => c.Evidence.Count)
                .ThenBy(c => c.Index)];

            foreach (Candidate overLimit in ordered.Skip(room))
            {
                Drop(IntakeDropReason.OverLimit, overLimit.Subject, $"limit {limit}");
            }

            return [.. ordered
                .Take(room)
                .Select(c => Suggestion.Raise(c.Draft, context.Role, context.WorkerRunId, c.Evidence, context.At))];
        }

        private Withdrawal? BuildWithdrawal(SuggestionWithdrawalRequest request, Suggestion suggestion, string subject)
        {
            if (request.Kind == WithdrawalKind.Implemented)
            {
                if (Withdrawal.Implemented.Parse(request.Note) is not Result<Withdrawal.Implemented>.Success implemented)
                {
                    Drop(IntakeDropReason.SchemaInvalid, subject, "note");
                    return null;
                }

                return implemented.Value;
            }

            if (request.Kind == WithdrawalKind.Resolved)
            {
                if (request.EntryIds.Count == 0)
                {
                    Drop(IntakeDropReason.SchemaInvalid, subject, "entry_ids");
                    return null;
                }

                return ResolveEvidence(request.EntryIds, suggestion.Target, subject) is { } evidence
                    ? new Withdrawal.Resolved(evidence)
                    : null;
            }

            if (request.SupersededBy is not { } supersededBy || supersededBy == request.SuggestionId)
            {
                Drop(IntakeDropReason.SchemaInvalid, subject, "superseded_by");
                return null;
            }

            if (!_given.ContainsKey(SuggestionId.From(supersededBy)))
            {
                Drop(IntakeDropReason.UnknownSuggestionId, subject, supersededBy.ToString());
                return null;
            }

            return new Withdrawal.Superseded(SuggestionId.From(supersededBy));
        }

        // Null, with the drop recorded, when an id names no supplied entry or an entry from a repository the target excludes.
        private List<EvidenceSnapshot>? ResolveEvidence(IEnumerable<string> entryIds, SuggestionTarget target, string subject)
        {
            List<EvidenceSnapshot> evidence = [];

            foreach (string entryId in entryIds.Distinct(StringComparer.Ordinal))
            {
                if (!_entries.TryGetValue(entryId.Trim(), out MetricEntry? entry))
                {
                    Drop(IntakeDropReason.UnknownEntry, subject, entryId);
                    return null;
                }

                if (!target.Accepts(entry))
                {
                    Drop(IntakeDropReason.ForeignRepositoryEntry, subject, entryId);
                    return null;
                }

                evidence.Add(EvidenceSnapshot.Of(entry, target));
            }

            return evidence;
        }

        // An open suggestion refuses a withdrawal only while its filing request is pending; the "filing_" prefix keeps
        // the filing token from reading as a state token.
        private static string WithdrawalRejectedDetail(Suggestion suggestion) =>
            suggestion is { State: SuggestionState.Open, FilingStatus: FilingStatus.Requested }
                ? $"filing_{FilingStatusTokens.Table.ToToken(FilingStatus.Requested)}"
                : SuggestionStateTokens.Table.ToToken(suggestion.State);

        private void Drop(IntakeDropReason reason, string subject, string detail) =>
            Drops.Add(new IntakeDrop(reason, subject, detail));
    }

    private sealed record Candidate(int Index, string Subject, SuggestionDraft Draft, List<EvidenceSnapshot> Evidence);
}
