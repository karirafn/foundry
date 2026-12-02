using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Intake;

/// <summary>A proposal whose every field passed its value object: everything a suggestion needs except its evidence.</summary>
internal sealed record SuggestionDraft(
    SuggestionTarget Target,
    SuggestionText Title,
    SuggestionText Summary,
    SuggestionText Change,
    IReadOnlyList<SuggestionText> AcceptanceCriteria,
    SuggestionType Type,
    Benefit Benefit,
    Effort Effort,
    Confidence Confidence,
    IReadOnlyList<MetricEntryId> EntryIds,
    IReadOnlyList<string> Files,
    SuggestionId? RevertOf)
{
    public const string SchemaInvalidCode = "schema_invalid";

    /// <summary>Builds the draft, or fails with <see cref="SchemaInvalidCode"/> and the first field that did not build as the message.</summary>
    public static Result<SuggestionDraft> Parse(SuggestionProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);

        if (SuggestionText.Create(proposal.Title) is not Result<SuggestionText>.Success title)
        {
            return Invalid("title");
        }

        if (SuggestionText.Create(proposal.Summary) is not Result<SuggestionText>.Success summary)
        {
            return Invalid("summary");
        }

        if (SuggestionText.Create(proposal.Change) is not Result<SuggestionText>.Success change)
        {
            return Invalid("change");
        }

        if (ParseAll(proposal.AcceptanceCriteria, SuggestionText.Create) is not { } criteria)
        {
            return Invalid("acceptance_criteria");
        }

        if (SuggestionTypeTokens.Table.FromToken(proposal.Type) is not { } type)
        {
            return Invalid("type");
        }

        if (Benefit.Create(proposal.Benefit) is not Result<Benefit>.Success benefit)
        {
            return Invalid("benefit");
        }

        if (EffortTokens.Table.FromToken(proposal.Effort) is not { } effort)
        {
            return Invalid("effort");
        }

        if (ConfidenceTokens.Table.FromToken(proposal.Confidence) is not { } confidence)
        {
            return Invalid("confidence");
        }

        if (ParseAll(proposal.EntryIds, MetricEntryId.Create) is not { } entryIds)
        {
            return Invalid("entry_ids");
        }

        if (ParseFiles(proposal.Files) is not { } files)
        {
            return Invalid("files");
        }

        return new SuggestionDraft(
            SuggestionTarget.From(proposal.TargetRepositoryId),
            title.Value,
            summary.Value,
            change.Value,
            criteria,
            type,
            benefit.Value,
            effort,
            confidence,
            [.. entryIds.Distinct()],
            files,
            proposal.RevertOf);
    }

    // Unlike the other lists, files may be missing or empty; a blank path is invalid.
    private static List<string>? ParseFiles(IReadOnlyList<string>? values)
    {
        List<string> files = [];

        foreach (string value in values ?? [])
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            files.Add(value.Trim());
        }

        return [.. files.Distinct(StringComparer.Ordinal)];
    }

    // Null when the list is missing, empty, or holds an item that does not build: each such list needs at least one item.
    private static List<T>? ParseAll<T>(IReadOnlyList<string>? values, Func<string?, Result<T>> create)
        where T : notnull
    {
        if (values is null || values.Count == 0)
        {
            return null;
        }

        List<T> parsed = [];

        foreach (string value in values)
        {
            if (create(value) is not Result<T>.Success success)
            {
                return null;
            }

            parsed.Add(success.Value);
        }

        return parsed;
    }

    private static Result<SuggestionDraft> Invalid(string field) =>
        Result<SuggestionDraft>.Fail(new Error(SchemaInvalidCode, field));
}
