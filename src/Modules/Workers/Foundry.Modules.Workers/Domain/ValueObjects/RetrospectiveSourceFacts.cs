using Foundry.Shared;

namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// The Foundry source a retrospective run read: <see cref="Commit"/> and the paths of every file in its tree, as the
/// Publisher reported them. A suggestion's <c>files</c> must name paths in this tree. Stored as JSON on the run, so the
/// commit is kept as its text.
/// </summary>
public sealed record RetrospectiveSourceFacts(string Commit, IReadOnlyList<string> Paths)
{
    public static RetrospectiveSourceFacts From(CommitSha commit, IReadOnlyList<string> paths) => new(commit.Value, [.. paths]);

    public bool Contains(string path) => Paths.Contains(path, StringComparer.Ordinal);
}
