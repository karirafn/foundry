using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.Outcome;

/// <summary>
/// Checks the <c>files</c> a retrospective names against the source it read: a Foundry suggestion may name only paths in
/// the commit's tree, and only when the run read the source, and must name at least one when it did; a suggestion for a
/// repository names none. An <c>implemented</c> withdrawal's files are its evidence, so they too must all be in the tree.
/// </summary>
internal static class RetrospectiveFileCheck
{
    internal const string FoundryTarget = "foundry";

    private const string ImplementedKind = "implemented";

    public sealed record Drop(string Title, string Reason);

    public sealed record Result(IReadOnlyList<RetrospectiveSuggestion> Kept, IReadOnlyList<Drop> Dropped);

    public sealed record WithdrawalDrop(string SuggestionId, string Reason);

    public sealed record WithdrawalResult(IReadOnlyList<RetrospectiveWithdrawal> Kept, IReadOnlyList<WithdrawalDrop> Dropped);

    public static Result Apply(IReadOnlyList<RetrospectiveSuggestion> suggestions, RetrospectiveSourceFacts? source)
    {
        List<RetrospectiveSuggestion> kept = [];
        List<Drop> dropped = [];

        foreach (RetrospectiveSuggestion suggestion in suggestions)
        {
            if (DropReason(suggestion, source) is { } reason)
            {
                dropped.Add(new Drop(suggestion.Title, reason));
                continue;
            }

            kept.Add(suggestion);
        }

        return new Result(kept, dropped);
    }

    public static WithdrawalResult Apply(IReadOnlyList<RetrospectiveWithdrawal> withdrawals, RetrospectiveSourceFacts? source)
    {
        List<RetrospectiveWithdrawal> kept = [];
        List<WithdrawalDrop> dropped = [];

        foreach (RetrospectiveWithdrawal withdrawal in withdrawals)
        {
            if (string.Equals(withdrawal.Kind, ImplementedKind, StringComparison.Ordinal)
                && PathReason(withdrawal.Files, source) is { } reason)
            {
                dropped.Add(new WithdrawalDrop(withdrawal.SuggestionId, reason));
                continue;
            }

            kept.Add(withdrawal);
        }

        return new WithdrawalResult(kept, dropped);
    }

    private static string? DropReason(RetrospectiveSuggestion suggestion, RetrospectiveSourceFacts? source)
    {
        bool targetsFoundry = string.Equals(suggestion.Target, FoundryTarget, StringComparison.Ordinal);

        if (suggestion.Files.Count == 0)
        {
            return targetsFoundry && source is not null
                ? $"it names no files although the run read commit {source.Commit}"
                : null;
        }

        if (!targetsFoundry)
        {
            return "a repository suggestion names files";
        }

        return PathReason(suggestion.Files, source);
    }

    private static string? PathReason(IReadOnlyList<string> files, RetrospectiveSourceFacts? source)
    {
        if (source is null)
        {
            return "it names files but the run read no source";
        }

        return files.FirstOrDefault(path => !source.Contains(path)) is { } missing
            ? $"'{missing}' is not in the tree of commit {source.Commit}"
            : null;
    }
}
