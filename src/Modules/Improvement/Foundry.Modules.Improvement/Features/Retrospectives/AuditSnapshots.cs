using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;

namespace Foundry.Modules.Improvement.Features.Retrospectives;

/// <summary>Describes an audit as the dashboard shows it, naming the provider host of its source repository.</summary>
internal sealed class AuditSnapshots(IRepositoryEligibilityQuery repositoryEligibilityQuery)
{
    private const string RunningResult = "running";

    public async Task<AuditSnapshot> DescribeAsync(Audit audit, CancellationToken cancellationToken) =>
        Describe(audit, await SourceHostAsync(audit.Input, cancellationToken));

    private static AuditSnapshot Describe(Audit audit, string? sourceHost) => new(
        AuditStatusTokens.Table.ToToken(audit.Status),
        audit.Status is AuditStatus.Completed or AuditStatus.Failed
            ? AuditStatusTokens.Table.ToToken(audit.Status)
            : RunningResult,
        audit.StartedAt,
        audit.ClaimedAt,
        audit.RunStartedAt,
        audit.EndedAt,
        audit.WorkerRunId,
        sourceHost,
        // Until the run starts, the reason fixed when the audit opened is the best known one.
        audit.Status is AuditStatus.Requested or AuditStatus.Claimed
            ? audit.Input.SourceUnavailableReason
            : audit.SourceUnavailableReason,
        audit.FailureCategory,
        audit.Counts is { } counts
            ? new AuditSnapshotCounts(counts.New, counts.Resighted, counts.Withdrawn, counts.Reverts, counts.Dropped)
            : null,
        audit.Summary,
        [.. audit.Friction.Select(item => new AuditSnapshotFriction(item.Category, item.Note))],
        audit.FailedDuring is { } failedDuring ? AuditStatusTokens.Table.ToToken(failedDuring) : null,
        audit.Status is AuditStatus.Failed ? audit.FailureReason : null);

    // An ineligible source repository has no host to report, as ClaimSkippedHandler treats it when it checks host pauses.
    private async Task<string?> SourceHostAsync(AuditInput input, CancellationToken cancellationToken)
    {
        if (input.SourceRepositoryId is not { } repositoryId)
        {
            return null;
        }

        IReadOnlyList<EligibleRepository> eligible = await repositoryEligibilityQuery.GetEligibleRepositoriesAsync(
            [repositoryId],
            cancellationToken);

        return eligible is [EligibleRepository repository] ? repository.Host : null;
    }
}
