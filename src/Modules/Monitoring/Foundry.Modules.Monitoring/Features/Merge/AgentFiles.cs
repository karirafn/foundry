using Foundry.Modules.Monitoring.Features.Providers.Merge;

namespace Foundry.Modules.Monitoring.Features.Merge;

/// <summary>
/// The files Claude Code loads as instructions or configuration, which a pull request may change only under a
/// person's review (ADR 0105): <c>CLAUDE.md</c>, <c>CLAUDE.local.md</c>, <c>AGENTS.md</c> and <c>.mcp.json</c> in
/// any directory, and anything under a <c>.claude</c> directory at any depth. Paths are repository-relative and
/// compared without regard to case.
/// </summary>
internal static class AgentFiles
{
    private static readonly string[] FileNames = ["CLAUDE.md", "CLAUDE.local.md", "AGENTS.md", ".mcp.json"];

    private const string ClaudeDirectory = ".claude";

    public static bool IsAgentFile(string path)
    {
        string[] segments = path.Split('/');

        return FileNames.Any(n => string.Equals(segments[^1], n, StringComparison.OrdinalIgnoreCase))
            || segments[..^1].Any(s => string.Equals(s, ClaudeDirectory, StringComparison.OrdinalIgnoreCase));
    }

    public static bool AnyIn(ChangedPaths changed) => changed.Paths.Any(IsAgentFile);
}
