using Foundry.Modules.Improvement.Domain.ValueObjects;

namespace Foundry.Modules.Improvement.Domain.Audits;

/// <summary>
/// Where an audit stands. The values are in lifecycle order: an audit only moves to a later one, and
/// <see cref="Completed"/> and <see cref="Failed"/> end it.
/// </summary>
internal enum AuditStatus
{
    Requested,
    Claimed,
    Running,
    Completed,
    Failed,
}

internal static class AuditStatusTokens
{
    public static TokenTable<AuditStatus> Table { get; } = new(
        ("requested", AuditStatus.Requested),
        ("claimed", AuditStatus.Claimed),
        ("running", AuditStatus.Running),
        ("completed", AuditStatus.Completed),
        ("failed", AuditStatus.Failed));
}
