using Foundry.Shared;

namespace Foundry.Modules.Improvement.Features.Retrospectives;

internal static class RetrospectiveErrors
{
    internal const string AuditRunningCode = "Improvement.AuditRunning";
    internal const string SelfImprovementOffCode = "Improvement.SelfImprovementOff";

    internal static readonly Error AuditRunning =
        new(AuditRunningCode, "An audit is already running; a new one can start once it ends.");

    internal static readonly Error SelfImprovementOff =
        new(SelfImprovementOffCode, "Self-improvement is off, so no retrospective is requested.");
}
