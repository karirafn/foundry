namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// The reasons a rebase by the Publisher resolves as skipped (ADR 0087); the issue routes as its Rebase Pending
/// Reason routes an unsynced outcome.
/// </summary>
public static class RebaseSkipReasons
{
    /// <summary>Transient failures (the provider, Docker or the Publisher container) exhausted the retry budget.</summary>
    public const string ProviderError = "provider-error";

    /// <summary>The provider refused the lease push with the account token, or the repository has no token to use.</summary>
    public const string PermissionDenied = "permission-denied";

    /// <summary>The source branch is protected against force pushes, so the provider refused the lease push.</summary>
    public const string ForcePushProtected = "force-push-protected";

    /// <summary>The pull request or its branch could not be found.</summary>
    public const string NotFound = "not-found";

    /// <summary>Every commit on the branch was already on the default branch, so the rebase left nothing to push.</summary>
    public const string AlreadyUpstream = "already-upstream";

    /// <summary>The branch head kept moving between the Publisher's fetch and its lease push.</summary>
    public const string StaleHead = "stale-head";

    /// <summary>
    /// A Before Ready rebase that spent its rounds (ADR 0128) found the branch behind the default branch again; it
    /// only read the branch, so the pull request enters review behind.
    /// </summary>
    public const string FellBehind = "fell-behind";
}
