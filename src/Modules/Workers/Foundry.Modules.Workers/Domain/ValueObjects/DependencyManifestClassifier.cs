namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// Tells whether a changed path is a <b>Dependency Manifest</b>: a file whose change can change the packages a
/// repository restores. Only a review that changes one runs the Dependency Scan. The file name decides, matched
/// case-insensitively, wherever the file sits.
/// </summary>
public static class DependencyManifestClassifier
{
    private static readonly HashSet<string> ManifestFileNames = new(
        [
            "nuget.config",
            "global.json",
            "packages.lock.json",
            "packages.config",
            "package.json",
            "package-lock.json",
            "pnpm-lock.yaml",
            "pnpm-workspace.yaml",
            "yarn.lock",
            "bun.lock",
        ],
        StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> ManifestExtensions =
        new([".csproj", ".fsproj", ".vbproj", ".props", ".targets"], StringComparer.OrdinalIgnoreCase);

    public static bool IsManifest(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        string fileName = Unquote(path).Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;

        return ManifestFileNames.Contains(fileName) || ManifestExtensions.Contains(Path.GetExtension(fileName));
    }

    /// <summary>Whether any of <paramref name="paths"/>, whatever its change status, is a Dependency Manifest.</summary>
    public static bool ContainsManifest(IEnumerable<ClassifiedPath> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return paths.Any(path => IsManifest(path.Path.Path));
    }

    // git quotes a path holding unusual characters; the quotes are not part of the file name.
    private static string Unquote(string path) =>
        path.Length >= 2 && path[0] == '"' && path[^1] == '"' ? path[1..^1] : path;
}
