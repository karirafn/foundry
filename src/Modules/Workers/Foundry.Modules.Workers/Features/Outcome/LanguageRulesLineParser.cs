using System.Text.RegularExpressions;

using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.Outcome;

/// <summary>Reads the single <c>FOUNDRY_LANGUAGE_RULES</c> line the entrypoint prints after <c>claude</c> exits.</summary>
internal static partial class LanguageRulesLineParser
{
    /// <summary>
    /// The run's language loads, or <see langword="null"/> (unknown) unless the log holds exactly one
    /// <c>FOUNDRY_LANGUAGE_RULES</c> line and every name on it is valid.
    /// </summary>
    public static LanguageLoads? Parse(string? log)
    {
        MatchCollection lines = LanguageRulesLinePattern().Matches(log ?? string.Empty);

        if (lines.Count != 1)
        {
            return null;
        }

        Match line = lines[0];

        return Names(line.Groups["loaded"].Value) is { } loaded
            && Names(line.Groups["skills"].Value) is { } skills
            && Names(line.Groups["failed"].Value) is { } failed
                ? LanguageLoads.TryCreate(loaded, skills, failed)
                : null;
    }

    // An empty list is written as nothing after '='; an empty segment inside a list is malformed.
    private static string[]? Names(string list)
    {
        if (list.Length == 0)
        {
            return [];
        }

        string[] names = list.Split(',');

        return names.Any(name => name.Length == 0) ? null : names;
    }

    // Anchored to the start of a line (after the optional Docker timestamp), like FOUNDRY_TOOLCHAIN.
    [GeneratedRegex(
        @"^(?:\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2}) )?FOUNDRY_LANGUAGE_RULES loaded=(?<loaded>[^ \r\n]*) skills=(?<skills>[^ \r\n]*) failed=(?<failed>[^ \r\n]*)\r?$",
        RegexOptions.ExplicitCapture | RegexOptions.Multiline,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex LanguageRulesLinePattern();
}
