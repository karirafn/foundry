namespace Foundry.Modules.Workers.Contracts;

/// <summary>Detail of a single worker run.</summary>
/// <remarks>
/// <c>InputTokens</c> is billable input (uncached + cache-read + cache-write);
/// <see langword="null"/> when any bucket is unknown, e.g. a run that predates cache-column persistence.
/// <para><c>Role</c> is the Worker Role the run was dispatched with (e.g. <c>implement</c>, <c>triage</c>).</para>
/// <para><c>IssueId</c> is <see langword="null"/> for a run with no issue (the <c>retrospective</c>).</para>
/// <para><c>Publish</c> is set on a run that pushed commits; <c>PublishRetry</c> while its state is <c>publish_failed</c>;
/// <c>DiscardsAt</c> while it holds unpublished work (ADR 0100), including a <c>publish_blocked</c> run (#788).</para>
/// </remarks>
public sealed record WorkerRunDetail(
    WorkerRunId WorkerRunId,
    Guid? IssueId,
    string Role,
    string State,
    string? FailureCategory,
    string? FailureSummary,
    string? ResultText,
    string? Subtype,
    bool? IsError,
    long? DurationMs,
    int? NumTurns,
    decimal? TotalCostUsd,
    long? InputTokens,
    int? OutputTokens,
    DateTimeOffset? LastActivityAt,
    bool HasStoredLog,
    DateTimeOffset? CancelRequestedAt,
    WorkerRunPublishDetail? Publish = null,
    WorkerRunPublishRetryDetail? PublishRetry = null,
    DateTimeOffset? DiscardsAt = null)
{
    /// <summary>The possible secrets that blocked the run's publish (#788); empty unless its state is <c>publish_blocked</c>.</summary>
    public IReadOnlyList<WorkerRunSecretFinding> SecretFindings { get; init; } = [];

    /// <summary>The files the Diff gate reverted before it pushed the run (#788); empty when it reverted none.</summary>
    public IReadOnlyList<WorkerRunRevertedFile> RevertedFiles { get; init; } = [];

    /// <summary>When the Diff gate blocked the run's publish; set only while its state is <c>publish_blocked</c>. A confirmation echoes it.</summary>
    public DateTimeOffset? PublishBlockedAt { get; init; }

    /// <summary>When an operator last confirmed the run's secret findings as false positives (#899); <see langword="null"/> when never.</summary>
    public DateTimeOffset? FalsePositivesConfirmedAt { get; init; }

    /// <summary>Every finding an operator confirmed as a false positive on this run (#899); empty when none.</summary>
    public IReadOnlyList<WorkerRunConfirmedFinding> ConfirmedFindings { get; init; } = [];

    /// <summary>
    /// The toolchain the run's container reported when it started (ADR 0109), in its order; <see langword="null"/> when
    /// the container reported none, or for a run recorded before runs kept it.
    /// </summary>
    public IReadOnlyList<WorkerRunTool>? Toolchain { get; init; }

    /// <summary>
    /// The failed tool calls by tool name and the binaries failed <c>Bash</c> calls reported as not found, counted from
    /// the run's transcript when it was captured and kept after it is pruned; <see langword="null"/> when unknown, as for a
    /// run with no captured transcript or a run recorded before runs kept them.
    /// </summary>
    public WorkerRunToolErrors? ToolErrors { get; init; }

    /// <summary>
    /// The friction the run's verdict reported, in its order; empty when it reported none. <see langword="null"/> when
    /// unknown: the run recorded no accepted verdict, or was recorded before verdicts reported friction. Each note is
    /// untrusted model text.
    /// </summary>
    public IReadOnlyList<WorkerRunFrictionItem>? Friction { get; init; }

    /// <summary>
    /// The valid review verdict a review run recorded, with the outcome code derived from it (ADR 0113);
    /// <see langword="null"/> for any other run and for a review run that ended without a valid verdict.
    /// </summary>
    public RecordedReviewVerdict? ReviewVerdict { get; init; }

    /// <summary>
    /// Whether code found that the reviewed change adds or modifies production code while adding or modifying no test
    /// (ADR 0114), independent of the reviewer's own tests assessment; <see langword="null"/> for a run without supplied
    /// review facts.
    /// </summary>
    public bool? ProductionChangedWithoutTests { get; init; }

    /// <summary>
    /// The acceptance criteria code supplied to a review run (ADR 0114), in order, which its verdict answers by id;
    /// <see langword="null"/> for a run without supplied review facts.
    /// </summary>
    public IReadOnlyList<WorkerRunReviewCriterion>? ReviewCriteria { get; init; }

    /// <summary>
    /// The Dependency Scan code supplied to a review run, with the recorded verdict's answer to each introduced
    /// finding; <see langword="null"/> for a run without scan facts, such as a carried approval or an older run.
    /// </summary>
    public WorkerRunDependencyScan? DependencyScan { get; init; }

    /// <summary>
    /// The kind of dispatch context the run was claimed with: <c>fresh</c>, <c>revision</c>, <c>continuation</c>,
    /// <c>triage</c> or <c>review</c>; <see langword="null"/> when unknown, as for a run recorded before runs kept it.
    /// </summary>
    public string? Kind { get; init; }

    /// <summary>
    /// The commit of the Foundry build that claimed the run; <see langword="null"/> when unknown, as for a build without
    /// a commit in its version or a run recorded before runs kept it.
    /// </summary>
    public string? FoundryCommit { get; init; }

    /// <summary>
    /// The subjects of the commits the run's publish pushed, oldest first; <see langword="null"/> when it pushed none, or
    /// for a run that finished before terminal runs kept them.
    /// </summary>
    public IReadOnlyList<string>? PublishedCommitSubjects { get; init; }

    /// <summary>
    /// The one-line pull request summary the run's verdict wrote, when it is a valid one (a single line of at most 72
    /// characters), as untrusted model text; <see langword="null"/> when it wrote none or an invalid one, or for a run
    /// that finished before terminal runs kept it.
    /// </summary>
    public string? PullRequestSummary { get; init; }

    /// <summary>The model written to the run's settings; <see langword="null"/> when none was written or it is unknown.</summary>
    public string? Model { get; init; }

    /// <summary>The effort written to the run's settings; <see langword="null"/> when none was written or it is unknown.</summary>
    public string? Effort { get; init; }

    /// <summary>When the run was claimed.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// When the run's container started; <see langword="null"/> until it starts, and for a run that never started one,
    /// such as a carried-over review or a bootstrap failure.
    /// </summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>
    /// When the run ended: the container's exit for a run still publishing, else when it completed or failed;
    /// <see langword="null"/> while it starts or runs.
    /// </summary>
    public DateTimeOffset? EndedAt { get; init; }
}

/// <summary>
/// A review run's Dependency Scan: each tool's status, the findings the change introduced (<c>SF1</c>…), and how
/// many findings the merge base already had.
/// </summary>
public sealed record WorkerRunDependencyScan(
    IReadOnlyList<WorkerRunScanTool> Tools,
    IReadOnlyList<WorkerRunIntroducedFinding> Introduced,
    int PreExistingCount);

/// <summary>
/// One scan tool's status. <c>Tool</c> is <c>dotnet</c> or <c>npm</c>; <c>Status</c> is <c>scanned</c>, <c>unchanged</c>,
/// <c>not_applicable</c> or <c>failed</c>; <c>FailureReason</c> is <c>restore</c>, <c>tool_error</c>,
/// <c>malformed_output</c> or <c>timeout</c>, and <see langword="null"/> unless the status is <c>failed</c>.
/// </summary>
public sealed record WorkerRunScanTool(string Tool, string Status, string? FailureReason);

/// <summary>
/// A finding the reviewed change introduced, by its id (<c>SF1</c>…). <c>Severity</c> is <c>Unknown</c>, <c>Low</c>,
/// <c>Moderate</c>, <c>High</c> or <c>Critical</c>. <c>Answer</c> is the recorded verdict's answer to it;
/// <see langword="null"/> without a verdict or when the verdict left it unanswered.
/// </summary>
public sealed record WorkerRunIntroducedFinding(
    string Id,
    string Severity,
    string PackageId,
    IReadOnlyList<string> ResolvedVersions,
    string AdvisoryUrl,
    IReadOnlyList<string> Projects,
    ReviewScanFindingAnswer? Answer);

/// <summary>An acceptance criterion supplied to a review run: its id (<c>AC1</c>…) and its text from the issue.</summary>
public sealed record WorkerRunReviewCriterion(string Id, string Text);

/// <summary>How many tool calls failed in a run, by tool name, and how many times each binary was not found.</summary>
public sealed record WorkerRunToolErrors(
    IReadOnlyDictionary<string, int> FailedToolCalls,
    IReadOnlyDictionary<string, int> MissingBinaries);

/// <summary>
/// One piece of friction a run's verdict reported: its category as the verdict schema's token (such as
/// <c>missing_tool</c>) and its note, which is untrusted model text.
/// </summary>
public sealed record WorkerRunFrictionItem(string Category, string Note);

/// <summary>One tool a run's container reported, such as <c>csharp-ls</c> <c>0.28.0</c>.</summary>
public sealed record WorkerRunTool(string Name, string Version);

/// <summary>Where the Diff gate found a possible secret. There is deliberately no member for the matched value.</summary>
public sealed record WorkerRunSecretFinding(string Path, int Line, string CommitSha, string RuleId);

/// <summary>A finding an operator confirmed as a false positive. There is deliberately no member for the matched value.</summary>
public sealed record WorkerRunConfirmedFinding(string Path, int Line, string RuleId);

/// <summary>
/// A file the Diff gate reverted; <c>Reason</c> is <c>oversized</c> or <c>binary</c>. <c>Sha256</c> identifies the
/// reverted bytes and <c>FileUrl</c> links to them at the run commit; both are null for a file recorded without its
/// identity, and <c>FileUrl</c> also for a run without a pull request.
/// </summary>
public sealed record WorkerRunRevertedFile(string Path, string Reason, long SizeBytes, string? Sha256, string? FileUrl);

/// <summary>What publishing the run pushed (ADR 0100); provider URLs are built by the API.</summary>
public sealed record WorkerRunPublishDetail(
    string HeadSha,
    string? HeadCommitUrl,
    string? PullRequestUrl,
    int BranchCommitCount);

/// <summary>
/// A run whose publish failed: the attempt it is on (or ended on, once exhausted), when it retries next
/// (<see langword="null"/> once exhausted), the redacted reason, and what holds it (a Publish Hold): <c>host_paused</c>,
/// <c>token_unusable</c>, <c>write_access_refused</c>, <c>write_access_denied</c>, or <see langword="null"/> when nothing does.
/// </summary>
public sealed record WorkerRunPublishRetryDetail(
    int AttemptNumber,
    int MaxAttempts,
    DateTimeOffset? NextAttemptAt,
    string Reason,
    string? HeldBy = null);
