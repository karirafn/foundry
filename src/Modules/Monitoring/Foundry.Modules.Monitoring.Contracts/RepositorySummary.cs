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
}
