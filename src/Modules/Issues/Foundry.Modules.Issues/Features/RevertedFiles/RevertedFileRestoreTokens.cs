using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

namespace Foundry.Modules.Issues.Features.RevertedFiles;

internal static class RevertedFileRestoreTokens
{
    internal static RevertedFileRestoreDetails? BuildRestoreDetails(RevertedFileRestoreStatus status) =>
        status switch
        {
            RevertedFileRestoreStatus.None => null,
            RevertedFileRestoreStatus.Pending pending => new RevertedFileRestoreDetails.Pending(pending.RequestedAt, pending.Files),
            RevertedFileRestoreStatus.Refused refused => new RevertedFileRestoreDetails.Refused(
                [.. refused.Reasons.Select(refusal => new RevertedFileRestoreReasonDetails(RefusalToken(refusal.Reason), refusal.Path))]),
            RevertedFileRestoreStatus.Failed => new RevertedFileRestoreDetails.Failed([]),
            _ => throw new InvalidOperationException($"Unknown restore status {status.GetType().Name}."),
        };

    internal static string RefusalToken(RevertedFileRestoreRefusalReason reason) =>
        reason switch
        {
            RevertedFileRestoreRefusalReason.BlobUnreachable => RevertedFileRestoreReasonDetails.BlobUnreachableReason,
            RevertedFileRestoreRefusalReason.PathChanged => RevertedFileRestoreReasonDetails.PathChangedReason,
            RevertedFileRestoreRefusalReason.StaleHead => RevertedFileRestoreReasonDetails.StaleHeadReason,
            _ => throw new InvalidOperationException($"Unknown restore refusal reason {reason}."),
        };
}
