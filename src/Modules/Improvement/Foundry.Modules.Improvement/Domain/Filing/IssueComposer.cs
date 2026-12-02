using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Filing;

/// <summary>
/// Composes the issue a suggestion is filed as, in the repository's issue format, from the suggestion's validated,
/// length-capped fields only (ADR 0134). Evidence appears as aggregate figures and Foundry run ids, and only evidence of
/// the target repository or of none; other monitored repositories' slugs in the prose are replaced.
/// </summary>
internal static class IssueComposer
{
    public const string SlugReplacement = "a monitored repository";

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    /// <param name="otherRepositorySlugs">Every monitored repository's slug except the filing repository's.</param>
    public static Result<IssueText> Compose(Suggestion suggestion, IReadOnlyCollection<string> otherRepositorySlugs)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        ArgumentNullException.ThrowIfNull(otherRepositorySlugs);

        Func<string, string> scrub = Scrubber(otherRepositorySlugs);
        List<EvidenceSnapshot> evidence = CitedEvidence(suggestion);

        StringBuilder body = new();
        body.Append("## Summary\n\n")
            .Append(scrub(suggestion.Summary.Value)).Append("\n\n")
            .Append(scrub(suggestion.Change.Value)).Append("\n\n")
            .Append("## Acceptance Criteria\n\n");

        foreach (SuggestionText criterion in suggestion.AcceptanceCriteria)
        {
            body.Append("- [ ] ").Append(OneLine(scrub(criterion.Value))).Append('\n');
        }

        body.Append("\n## Type\n\n")
            .Append(SuggestionTypeTokens.Table.ToToken(suggestion.Type)).Append("\n\n")
            .Append("## Notes\n\n")
            .Append(CultureInfo.InvariantCulture, $"- Benefit: {suggestion.Benefit.Value} of {Benefit.Max}\n")
            .Append(CultureInfo.InvariantCulture, $"- Effort: {EffortTokens.Table.ToToken(suggestion.Effort)}\n")
            .Append(CultureInfo.InvariantCulture, $"- Confidence: {ConfidenceTokens.Table.ToToken(suggestion.Confidence)}\n");

        AppendMetrics(body, evidence);
        AppendRuns(body, evidence);

        if (suggestion.Target.IsFoundry && suggestion.Files.Count > 0)
        {
            body.Append("- Files:\n");

            foreach (string file in suggestion.Files)
            {
                body.Append("  - `").Append(OneLine(scrub(file)).Replace('`', '\'')).Append("`\n");
            }
        }

        string title = OneLine(scrub(suggestion.Title.Value));

        if (title.Length > IssueText.MaxTitleLength)
        {
            title = title[..IssueText.MaxTitleLength];
        }

        return IssueText.Create(title, body.ToString());
    }

    // The newest snapshot of each cited entry, keeping only entries of no repository or of the target's own: a Foundry
    // target has no repository, so every repository-scoped entry is left out.
    private static List<EvidenceSnapshot> CitedEvidence(Suggestion suggestion)
    {
        Dictionary<string, EvidenceSnapshot> newest = new(StringComparer.Ordinal);

        foreach (Sighting sighting in suggestion.Sightings.OrderBy(s => s.RecordedAt))
        {
            foreach (EvidenceSnapshot snapshot in sighting.Evidence)
            {
                if (snapshot.RepositoryId is null || snapshot.RepositoryId == suggestion.TargetRepositoryId)
                {
                    newest[snapshot.EntryId] = snapshot;
                }
            }
        }

        return [.. newest.Values.OrderBy(s => s.EntryId, StringComparer.Ordinal)];
    }

    private static void AppendMetrics(StringBuilder body, List<EvidenceSnapshot> evidence)
    {
        if (evidence.Count == 0)
        {
            return;
        }

        body.Append("- Cited metrics:\n");

        foreach (EvidenceSnapshot snapshot in evidence)
        {
            body.Append("  - `").Append(snapshot.EntryId).Append("`: ").Append(Format(snapshot.Value));

            if (snapshot.Denominator is { } denominator)
            {
                body.Append(" of ").Append(Format(denominator));
            }

            body.Append('\n');
        }
    }

    private static void AppendRuns(StringBuilder body, List<EvidenceSnapshot> evidence)
    {
        List<Guid> runIds = [.. evidence.SelectMany(e => e.RunIds).Distinct()];

        if (runIds.Count == 0)
        {
            return;
        }

        body.Append("- Sightings (Foundry run ids): ")
            .AppendJoin(", ", runIds.Select(id => id.ToString()))
            .Append('\n');
    }

    private static string Format(decimal? value) =>
        value is { } known ? known.ToString("0.####", CultureInfo.InvariantCulture) : "unknown";

    private static string OneLine(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // A slug matches whole: not as part of a longer name or path segment, in any letter case.
    private static Func<string, string> Scrubber(IReadOnlyCollection<string> slugs)
    {
        List<Regex> patterns =
        [
            .. slugs
                .Where(slug => !string.IsNullOrWhiteSpace(slug))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(slug => slug.Length)
                .Select(slug => new Regex(
                    $@"(?<![\w.\-/]){Regex.Escape(slug.Trim())}(?![\w\-/]|\.\w)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    MatchTimeout)),
        ];

        return text => patterns.Aggregate(text, (current, pattern) => pattern.Replace(current, SlugReplacement));
    }
}
