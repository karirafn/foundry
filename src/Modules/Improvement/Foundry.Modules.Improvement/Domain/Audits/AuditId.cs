using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Audits;

/// <summary>The audit's id; its Metrics Packet and its retrospective run carry the same value.</summary>
internal readonly record struct AuditId(Guid Value) : IStronglyTypedId<AuditId>
{
    public static AuditId New() => new(Guid.CreateVersion7());

    public static AuditId From(Guid value) => new(value);
}
