namespace Foundry.Modules.Monitoring.Contracts;

public sealed record RepositorySummary(
    Guid Id,
    string Slug,
    Guid AccountId,
    string AccountName,
    string ProviderType,
    int? PollIntervalSeconds,
    bool IsActive,
    int Position,
    int MaxConcurrentWorkers,
    int EffectivePollIntervalSeconds,
    bool PollIntervalIsDefault,
    DateTimeOffset? LastPolledAt = null,
    RepositoryEligibilityInfo? Eligibility = null,
    DateTimeOffset? UntrackSuppressedSince = null,
    string WebhookStatus = RepositorySummary.WebhookNotConfigured,
    bool RebaseAfterRun = true,
    bool MergeWhenChecksPass = false,
    bool ReviewPullRequests = true,
    bool BranchRulesUnavailableOnPlan = false,
    DateTimeOffset? BranchRulesWriteRefusedAt = null)
{
    public const string WebhookNotConfigured = "not-configured";

    /// <summary>
    /// The paths whose pull requests a person merges even when every check passes (ADR 0105). Declared here rather
    /// than as a parameter because every parameter after <see cref="ReviewPullRequests"/> has a default, and the list
    /// must never be null on the wire.
    /// </summary>
    public IReadOnlyList<string> PersonMergedPaths { get; init; } = [];
}
