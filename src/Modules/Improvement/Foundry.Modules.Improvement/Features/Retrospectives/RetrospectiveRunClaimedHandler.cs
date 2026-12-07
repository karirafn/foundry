using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Retrospectives;

/// <summary>Moves the audit to claimed when its retrospective run takes a Worker Slot.</summary>
[IntegrationEventHandlerIdentity("Improvement.RetrospectiveRunClaimed")]
internal sealed partial class RetrospectiveRunClaimedHandler(
    DbContext dbContext,
    AuditUpdates updates,
    ILogger<RetrospectiveRunClaimedHandler> logger) : IIntegrationEventHandler<RetrospectiveRunClaimed>
{
    public async Task HandleAsync(RetrospectiveRunClaimed @event, CancellationToken cancellationToken)
    {
        AuditId auditId = AuditId.From(@event.AuditId);
        Audit? audit = await dbContext.Set<Audit>().SingleOrDefaultAsync(a => a.Id == auditId, cancellationToken);

        if (audit is null || !audit.Claim(@event.WorkerRunId.Value, @event.ClaimedAt))
        {
            LogIgnored(@event.WorkerRunId.Value, @event.AuditId);
            return;
        }

        await updates.SaveAsync(audit, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Ignored the claim of retrospective run {WorkerRunId} for audit {AuditId}: it does not exist or has moved past it")]
    private partial void LogIgnored(Guid workerRunId, Guid auditId);
}
