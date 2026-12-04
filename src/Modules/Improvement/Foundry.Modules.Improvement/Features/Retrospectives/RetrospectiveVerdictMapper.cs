using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Improvement.Features.Retrospectives;

/// <summary>
/// Turns a completed retrospective's arrays into an intake verdict. What cannot even reach intake is dropped here: a
/// target other than <c>foundry</c> or a monitored repository the run was given, and a suggestion id that is not an id.
/// </summary>
internal static class RetrospectiveVerdictMapper
{
    public const string FoundryTarget = "foundry";

    public static MappedVerdict Map(RetrospectiveRunCompleted completed, AuditInput input)
    {
        ArgumentNullException.ThrowIfNull(completed);
        ArgumentNullException.ThrowIfNull(input);

        HashSet<Guid> repositoryIds = [.. input.RepositoryIds];
        List<IntakeDrop> drops = [];
        List<SuggestionProposal> proposals = [];
        List<SuggestionCitation> citations = [];
        List<SuggestionWithdrawalRequest> withdrawals = [];

        for (int index = 0; index < completed.Suggestions.Count; index++)
        {
            RetrospectiveSuggestion suggestion = completed.Suggestions[index];
            string subject = $"suggestion {index + 1}";

            if (ResolveTarget(suggestion.Target, repositoryIds, out MonitoredRepositoryId? target))
            {
                proposals.Add(ToProposal(suggestion, target, revertOf: null));
            }
            else
            {
                drops.Add(new IntakeDrop(IntakeDropReason.SchemaInvalid, subject, "target"));
            }
        }

        for (int index = 0; index < completed.Reverts.Count; index++)
        {
            RetrospectiveSuggestion revert = completed.Reverts[index];
            string subject = $"revert {index + 1}";

            if (!ResolveTarget(revert.Target, repositoryIds, out MonitoredRepositoryId? target))
            {
                drops.Add(new IntakeDrop(IntakeDropReason.SchemaInvalid, subject, "target"));
            }
            else if (!Guid.TryParse(revert.RevertOf, out Guid revertOf))
            {
                drops.Add(new IntakeDrop(IntakeDropReason.UnknownSuggestionId, subject, revert.RevertOf ?? "revert_of"));
            }
            else
            {
                proposals.Add(ToProposal(revert, target, SuggestionId.From(revertOf)));
            }
        }

        foreach (RetrospectiveSighting sighting in completed.Sightings)
        {
            if (Guid.TryParse(sighting.SuggestionId, out Guid suggestionId))
            {
                citations.Add(new SuggestionCitation(suggestionId, sighting.Evidence, sighting.ReRaiseReason));
            }
            else
            {
                drops.Add(new IntakeDrop(
                    IntakeDropReason.UnknownSuggestionId,
                    $"citation of {sighting.SuggestionId}",
                    sighting.SuggestionId));
            }
        }

        foreach (RetrospectiveWithdrawal withdrawal in completed.Withdrawals)
        {
            if (ToWithdrawalRequest(withdrawal) is { } request)
            {
                withdrawals.Add(request);
            }
            else
            {
                drops.Add(WithdrawalDrop(withdrawal));
            }
        }

        return new MappedVerdict(new ImprovementVerdict(proposals, citations, withdrawals), drops);
    }

    private static bool ResolveTarget(string target, HashSet<Guid> repositoryIds, out MonitoredRepositoryId? resolved)
    {
        resolved = null;

        if (string.Equals(target, FoundryTarget, StringComparison.Ordinal))
        {
            return true;
        }

        if (Guid.TryParse(target, out Guid repositoryId) && repositoryIds.Contains(repositoryId))
        {
            resolved = MonitoredRepositoryId.From(repositoryId);
            return true;
        }

        return false;
    }

    private static SuggestionProposal ToProposal(
        RetrospectiveSuggestion suggestion,
        MonitoredRepositoryId? target,
        SuggestionId? revertOf) =>
        new(
            target,
            suggestion.Title,
            suggestion.Summary,
            suggestion.Change,
            suggestion.AcceptanceCriteria,
            suggestion.Type,
            suggestion.Benefit,
            suggestion.Effort,
            suggestion.Confidence,
            suggestion.Evidence,
            revertOf,
            suggestion.Files);

    private static SuggestionWithdrawalRequest? ToWithdrawalRequest(RetrospectiveWithdrawal withdrawal)
    {
        if (!Guid.TryParse(withdrawal.SuggestionId, out Guid suggestionId))
        {
            return null;
        }

        return withdrawal.Kind switch
        {
            "resolved" => new SuggestionWithdrawalRequest(suggestionId, WithdrawalKind.Resolved, withdrawal.Evidence, null),

            // A missing successor reaches intake, which drops it as schema-invalid; an unreadable one is dropped here.
            "superseded" when withdrawal.SupersededBy is null =>
                new SuggestionWithdrawalRequest(suggestionId, WithdrawalKind.Superseded, withdrawal.Evidence, null),
            "superseded" when Guid.TryParse(withdrawal.SupersededBy, out Guid supersededBy) =>
                new SuggestionWithdrawalRequest(suggestionId, WithdrawalKind.Superseded, withdrawal.Evidence, supersededBy),

            // Its files were checked against the source commit in Workers; Improvement keeps only the note.
            "implemented" =>
                new SuggestionWithdrawalRequest(suggestionId, WithdrawalKind.Implemented, [], null, withdrawal.Note),
            _ => null,
        };
    }

    private static IntakeDrop WithdrawalDrop(RetrospectiveWithdrawal withdrawal)
    {
        string subject = $"withdrawal of {withdrawal.SuggestionId}";

        if (!Guid.TryParse(withdrawal.SuggestionId, out _))
        {
            return new IntakeDrop(IntakeDropReason.UnknownSuggestionId, subject, withdrawal.SuggestionId);
        }

        return withdrawal.Kind is "resolved" or "superseded"
            ? new IntakeDrop(IntakeDropReason.UnknownSuggestionId, subject, withdrawal.SupersededBy ?? "superseded_by")
            : new IntakeDrop(IntakeDropReason.SchemaInvalid, subject, "kind");
    }
}

/// <summary>The verdict for intake, and what was dropped before it could reach intake.</summary>
internal sealed record MappedVerdict(ImprovementVerdict Verdict, IReadOnlyList<IntakeDrop> Drops);
