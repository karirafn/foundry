namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// The reasons Foundry's own merge of a pull request resolves as <c>skipped</c> (ADR 0105). Every one sends the
/// issue to review, where a person decides.
/// </summary>
public static class MergeSkipReasons
{
    /// <summary>The provider refused the merge: conflicts, a branch rule, missing approvals, or no merge implementation.</summary>
    public const string NotMergeable = "not_mergeable";

    /// <summary>The account's token may not merge the pull request.</summary>
    public const string Unauthorized = "unauthorized";

    /// <summary>New commits reached the pull request after its checks verdict, so the pinned merge was refused.</summary>
    public const string HeadMoved = "head_moved";

    /// <summary>Transient provider failures (5xx, timeouts, rate limits) exhausted the retry budget.</summary>
    public const string ProviderError = "provider_error";

    /// <summary>
    /// The pull request kept falling behind the default branch: its merge was refused as behind again after every
    /// catch-up round its queue entry allows (ADR 0111).
    /// </summary>
    public const string FellBehind = "fell_behind";

    /// <summary>A catch-up rebase could not bring the pull request up to date with the default branch (ADR 0111).</summary>
    public const string CatchUpFailed = "catch_up_failed";

    /// <summary>
    /// A person converted the pull request back to a draft after Foundry marked it ready for review; Foundry never
    /// undoes a person's re-draft, so it attempts no merge.
    /// </summary>
    public const string Draft = "draft";

    /// <summary>
    /// The pull request changes a CI file, or its full changed-file list could not be read; human review is the gate
    /// for CI/CD files (ADR 0100).
    /// </summary>
    public const string CiFiles = "ci_files";

    /// <summary>
    /// The pull request changes a file Claude Code loads as instructions or configuration; those files steer later
    /// runs and are the conventions the review role judges against, so a person approves each change (ADR 0105).
    /// </summary>
    public const string AgentFiles = "agent_files";

    /// <summary>
    /// The pull request changes a path on the repository's list of paths a person merges, which the operator sets
    /// in Foundry's settings (ADR 0105).
    /// </summary>
    public const string PersonMergedPaths = "person_merged_paths";
}
