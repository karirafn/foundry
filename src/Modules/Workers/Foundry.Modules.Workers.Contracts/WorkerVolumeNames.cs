namespace Foundry.Modules.Workers.Contracts;

public static class WorkerVolumeNames
{
    public const string CredentialVolumeName = "foundry-claude-credentials";
    public const string ClaudeConfigContainerPath = "/home/node/.claude";
    public const string ClaudeConfigDirEnvVar = "CLAUDE_CONFIG_DIR";

    /// <summary>
    /// Where a worker mounts the credential volume: a dedicated directory outside its Claude config dir,
    /// so the worker's config dir stays container-local and only the OAuth credentials are shared.
    /// </summary>
    public const string WorkerCredentialContainerPath = "/home/node/.claude-credentials";

    /// <summary>
    /// Points the Claude Code CLI's credential store (<c>.credentials.json</c> and its refresh lock) at a
    /// directory other than <see cref="ClaudeConfigDirEnvVar"/>.
    /// </summary>
    public const string ClaudeSecureStorageDirEnvVar = "CLAUDE_SECURESTORAGE_CONFIG_DIR";

    public const string DataRootVolumeNamePrefix = "foundry-worker-docker-";
    public const string DataRootContainerPath = "/home/node/.local/share/docker";

    public static string DataRootVolumeName(WorkerRunId runId) => $"{DataRootVolumeNamePrefix}{runId.Value}";

    /// <summary>
    /// The per-run Hand-off volume (ADR 0100), shared by the Publisher and the worker. It holds only the run's
    /// bundles (<c>in/base.bundle</c>, later <c>out/run.bundle</c>), never a working repository.
    /// </summary>
    public const string HandOffVolumeNamePrefix = "foundry-handoff-";
    public const string HandOffContainerPath = "/handoff";

    public static string HandOffVolumeName(WorkerRunId runId) => $"{HandOffVolumeNamePrefix}{runId.Value}";

    /// <summary>A Checks Run's own Hand-off volume (ADR 0146): it holds only the checked commit's base bundle.</summary>
    public static string HandOffVolumeName(ChecksRunId checksRunId) => $"{HandOffVolumeNamePrefix}{checksRunId.Value}";

    /// <summary>
    /// The per-issue screenshot volume: Publish replaces it with each run's attached screenshot files, a review run
    /// mounts it read-only, and it is removed when the issue completes. It outlives every run, so it is labelled with
    /// the issue, never a run. The id is a raw <see cref="Guid"/> because the Issues contracts depend on these.
    /// </summary>
    public const string ScreenshotsVolumeNamePrefix = "foundry-screenshots-";
    public const string ScreenshotsPublisherContainerPath = "/screenshots";
    public const string ScreenshotsReviewContainerPath = "/handoff/in/review/screenshots";

    public const string ScreenshotsIssueLabelKey = "foundry.issue-id";

    public static string ScreenshotsVolumeName(Guid issueId) => $"{ScreenshotsVolumeNamePrefix}{issueId}";
}
