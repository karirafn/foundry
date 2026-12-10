using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Retrospectives;

/// <summary>Ends the audit as failed with the run's failure category and reason, so a new audit may open.</summary>
[IntegrationEventHandlerIdentity("Improvement.RetrospectiveRunFailed")]
internal sealed partial class RetrospectiveRunFailedHandler(
    DbContext dbContext,
    AuditUpdates updates,
    ILogger<RetrospectiveRunFailedHandler> logger) : IIntegrationEventHandler<RetrospectiveRunFailed>
{
    public async Task HandleAsync(RetrospectiveRunFailed @event, CancellationToken cancellationToken)
    {
        AuditId auditId = AuditId.From(@event.AuditId);
        Audit? audit = await dbContext.Set<Audit>().SingleOrDefaultAsync(a => a.Id == auditId, cancellationToken);

        if (audit is null || !audit.Fail(@event.WorkerRunId.Value, @event.Category, @event.Reason, @event.FailedAt))
        {
            LogIgnored(@event.AuditId, @event.Category);
            return;
        }

        await updates.SaveAsync(audit, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Ignored the {Category} failure of audit {AuditId}: it does not exist or has already ended")]
    private partial void LogIgnored(Guid auditId, string category);
}
