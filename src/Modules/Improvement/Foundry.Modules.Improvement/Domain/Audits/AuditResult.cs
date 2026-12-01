using Foundry.Modules.Improvement.Domain.ValueObjects;

namespace Foundry.Modules.Improvement.Domain.Audits;

/// <summary>How an ended audit's retrospective run ended.</summary>
internal enum AuditResult
{
    Completed,
    Failed,
}

internal static class AuditResultTokens
{
    public static TokenTable<AuditResult> Table { get; } = new(
        ("completed", AuditResult.Completed),
        ("failed", AuditResult.Failed));
}
