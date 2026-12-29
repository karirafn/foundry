namespace Foundry.WebApi.Persistence;

internal enum VolumeComparison
{
    Same,
    Different,
    Undetermined,
}

/// <summary>
/// Tells whether two paths are on one volume by comparing path strings only, so a path that does not exist yet is
/// still compared. Two mount points on one physical disk count as two volumes; .NET has no portable way to tell.
/// </summary>
/// <param name="mountPoints">The mounted file systems' root directories; read on Linux and macOS only.</param>
internal sealed class VolumeResolver(Func<IEnumerable<string>> mountPoints)
{
    public static VolumeResolver System { get; } =
        new(() => DriveInfo.GetDrives().Select(drive => drive.RootDirectory.FullName));

    public VolumeComparison Compare(string first, string second)
    {
        string? firstVolume;
        string? secondVolume;
        try
        {
            firstVolume = VolumeOf(first);
            secondVolume = VolumeOf(second);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return VolumeComparison.Undetermined;
        }

        if (string.IsNullOrEmpty(firstVolume) || string.IsNullOrEmpty(secondVolume))
        {
            return VolumeComparison.Undetermined;
        }

        return string.Equals(firstVolume, secondVolume, Comparison)
            ? VolumeComparison.Same
            : VolumeComparison.Different;
    }

    private static StringComparison Comparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private string? VolumeOf(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
        {
            return Path.GetPathRoot(fullPath);
        }

        string? longest = null;
        foreach (string mountPoint in mountPoints())
        {
            string candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mountPoint));
            if (Contains(candidate, fullPath) && (longest is null || candidate.Length > longest.Length))
            {
                longest = candidate;
            }
        }

        return longest;
    }

    private static bool Contains(string mountPoint, string path)
    {
        if (string.Equals(Path.TrimEndingDirectorySeparator(path), mountPoint, Comparison))
        {
            return true;
        }

        string prefix = Path.EndsInDirectorySeparator(mountPoint) ? mountPoint : mountPoint + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, Comparison);
    }
}
