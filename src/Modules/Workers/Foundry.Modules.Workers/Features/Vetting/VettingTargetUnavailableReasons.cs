namespace Foundry.Modules.Workers.Features.Vetting;

/// <summary>
/// Why a vetting run reads no checkout of the repository its suggestion targets, when Foundry decides it before the
/// Publisher runs. A reason the Publisher reports (e.g. <c>no_default_branch</c>) is recorded as it reports it.
/// </summary>
internal static class VettingTargetUnavailableReasons
{
    public const string RepositoryRemoved = "repository_removed";

    public const string NoGitPat = "no_git_pat";
}
