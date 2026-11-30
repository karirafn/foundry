namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// The reasons a post-run rebase resolves as <c>skipped</c> (ADR 0087). Every one fails open: the issue
/// moves on to the checks gate with its branch possibly behind the default branch.
/// </summary>
public static class RebaseSkipReasons
{
    /// <summary>The provider accepted the rebase but no new head appeared within the landing bound.</summary>
    public const string Timeout = "timeout";

    /// <summary>Transient provider failures (5xx, timeouts, rate limits) exhausted the retry budget.</summary>
    public const string ProviderError = "provider-error";

    /// <summary>The provider has no rebase implementation.</summary>
    public const string Unsupported = "unsupported";

    /// <summary>The token may not update the pull request branch.</summary>
    public const string PermissionDenied = "permission-denied";

    /// <summary>
    /// The source branch is protected against force pushes, so the provider refuses to rebase it (GitLab
    /// <c>403 Source branch is protected from force push</c>).
    /// </summary>
    public const string ForcePushProtected = "force-push-protected";

    /// <summary>
    /// The provider ran the rebase and reported it failed for a reason other than a conflict (GitLab
    /// <c>merge_error</c> without a conflict signal).
    /// </summary>
    public const string RebaseFailed = "rebase-failed";

    /// <summary>The pull request or its branch could not be found.</summary>
    public const string NotFound = "not-found";

    /// <summary>Every commit on the branch was already on the default branch, so the rebase left nothing to push.</summary>
    public const string AlreadyUpstream = "already-upstream";

    /// <summary>The branch head kept moving between the Publisher's fetch and its lease push.</summary>
    public const string StaleHead = "stale-head";

    /// <summary>The provider refused the rebase with an error the classifier does not recognise.</summary>
    public const string UnrecognisedError = "unrecognised-error";

    /// <summary>
    /// A Before Ready rebase that spent its rounds (ADR 0128) found the branch behind the default branch again; it
    /// only read the branch, so the pull request enters review behind.
    /// </summary>
    public const string FellBehind = "fell-behind";
}
