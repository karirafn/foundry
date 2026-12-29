using System.Text.RegularExpressions;

namespace Foundry.Modules.Workers.Features.Outcome;

/// <summary>Finds the <c>FOUNDRY_ENTRYPOINT_END</c> line the worker entrypoint writes from its <c>EXIT</c> trap.</summary>
internal static partial class EntrypointEndLineParser
{
    public static bool Found(string? log) => EntrypointEndLinePattern().IsMatch(log ?? string.Empty);

    // Anchored to the start of a line (after the optional Docker timestamp), like FOUNDRY_CLAUDE_SIGNALED, so an agent
    // that only mentions the marker inside other output does not count.
    [GeneratedRegex(
        @"^(?:\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2}) )?FOUNDRY_ENTRYPOINT_END status=[0-9]+\r?$",
        RegexOptions.ExplicitCapture | RegexOptions.Multiline,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex EntrypointEndLinePattern();
}
