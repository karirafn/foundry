namespace Foundry.Modules.Workers.Contracts;

/// <summary>A repository's Checks Script, the file a Checks Run executes (ADR 0146).</summary>
public static class ChecksScript
{
    /// <summary>
    /// The script's path in the repository, which also names the failing check a Foundry-run verdict reports, so a fix
    /// run can find the run's stored log by it.
    /// </summary>
    public const string Path = ".foundry/checks.sh";
}
