using Foundry.Modules.Monitoring.Features.Providers.Merge;
using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Monitoring.Features.Merge;

/// <summary>
/// The CI files a pull request may change only under a person's review (ADR 0100, ADR 0105): GitHub workflows and
/// composite actions, GitLab CI files, and the Checks Script. Paths are repository-relative and compared without
/// regard to case.
/// </summary>
internal static class CiFiles
{
    private static readonly string[] Directories = [".github/workflows/", ".github/actions/", ".gitlab/ci/"];

    private static readonly string[] FileNames = ["action.yml", "action.yaml"];

    private const string GitLabCiSuffix = ".gitlab-ci.yml";

    public static bool IsCiFile(string path)
    {
        string fileName = path[(path.LastIndexOf('/') + 1)..];

        return Directories.Any(d => path.StartsWith(d, StringComparison.OrdinalIgnoreCase))
            || FileNames.Any(n => string.Equals(fileName, n, StringComparison.OrdinalIgnoreCase))
            || fileName.EndsWith(GitLabCiSuffix, StringComparison.OrdinalIgnoreCase)
            || string.Equals(path, ChecksScript.Path, StringComparison.OrdinalIgnoreCase);
    }

    public static bool AnyIn(ChangedPaths changed) => changed.Paths.Any(IsCiFile);
}
