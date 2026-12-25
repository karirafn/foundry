using System.Globalization;
using System.Text.RegularExpressions;

namespace Foundry.Modules.Workers.Features.Outcome;

/// <summary>What the entrypoint's <c>FOUNDRY_CLAUDE_SIGNALED</c> line reported when Claude died of a signal.</summary>
/// <param name="Signal">The signal that ended Claude.</param>
/// <param name="OomKill">The container cgroup's <c>memory.events</c> <c>oom_kill</c> count.</param>
internal sealed record ClaudeSignaled(int Signal, long OomKill);

/// <summary>Reads the <c>FOUNDRY_CLAUDE_SIGNALED</c> lines the entrypoint prints each time Claude dies of a signal.</summary>
internal static partial class ClaudeSignaledLineParser
{
    /// <summary>
    /// The last well-formed line's report, or <see langword="null"/> when no line carries a numeric <c>signal=</c>
    /// and <c>oom_kill=</c>. The last decides: a resumed Claude that was killed again prints a second line.
    /// </summary>
    public static ClaudeSignaled? Parse(string? log)
    {
        MatchCollection lines = ClaudeSignaledLinePattern().Matches(log ?? string.Empty);

        for (int index = lines.Count - 1; index >= 0; index--)
        {
            Match line = lines[index];

            if (int.TryParse(line.Groups["signal"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int signal)
                && long.TryParse(line.Groups["oomKill"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long oomKill))
            {
                return new ClaudeSignaled(signal, oomKill);
            }
        }

        return null;
    }

    // Anchored to the start of a line (after the optional Docker timestamp), like FOUNDRY_LANGUAGE_RULES. A field whose
    // value is not all digits (cgroup_value prints '?' for a counter it cannot read) leaves the line unmatched.
    [GeneratedRegex(
        @"^(?:\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2}) )?FOUNDRY_CLAUDE_SIGNALED [^\r\n]*?\bsignal=(?<signal>[0-9]+)(?=[ \r]|$)[^\r\n]*?\boom_kill=(?<oomKill>[0-9]+)(?=[ \r]|$)",
        RegexOptions.ExplicitCapture | RegexOptions.Multiline,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex ClaudeSignaledLinePattern();
}
