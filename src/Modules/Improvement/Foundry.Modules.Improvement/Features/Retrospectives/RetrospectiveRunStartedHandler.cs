using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Retrospectives;

/// <summary>Moves the audit to running with the retrospective run that started and the source it reads.</summary>
[IntegrationEventHandlerIdentity("Improvement.RetrospectiveRunStarted")]
internal sealed partial class RetrospectiveRunStartedHandler(
    DbContext dbContext,
    AuditUpdates updates,
    ILogger<RetrospectiveRunStartedHandler> logger) : IIntegrationEventHandler<RetrospectiveRunStarted>
{
    public async Task HandleAsync(RetrospectiveRunStarted @event, CancellationToken cancellationToken)
    {
        AuditId auditId = AuditId.From(@event.AuditId);
        Audit? audit = await dbContext.Set<Audit>().SingleOrDefaultAsync(a => a.Id == auditId, cancellationToken);

        if (audit is null
            || !audit.Begin(@event.WorkerRunId.Value, @event.Commit, @event.SourceUnavailableReason, @event.StartedAt))
        {
            LogIgnored(@event.AuditId, @event.WorkerRunId.Value);
            return;
        }

        await updates.SaveAsync(audit, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Retrospective run {WorkerRunId} started for audit {AuditId}, which does not exist or has moved past it")]
    private partial void LogIgnored(Guid auditId, Guid workerRunId);
}
