using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Intake;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Retrospectives;

/// <summary>
/// Takes a retrospective's verdict in against what its audit supplied (the packet's entries and every suggestion in the
/// input), then completes the audit with the verdict's summary, friction and counts, in one transaction so a redelivery finds the audit ended.
/// </summary>
[IntegrationEventHandlerIdentity("Improvement.RetrospectiveRunCompleted")]
internal sealed partial class RetrospectiveRunCompletedHandler(
    DbContext dbContext,
    VerdictIntake intake,
    AuditUpdates updates,
    ILogger<RetrospectiveRunCompletedHandler> logger) : IIntegrationEventHandler<RetrospectiveRunCompleted>
{
    public async Task HandleAsync(RetrospectiveRunCompleted @event, CancellationToken cancellationToken)
    {
        AuditId auditId = AuditId.From(@event.AuditId);
        Audit? audit = await dbContext.Set<Audit>().SingleOrDefaultAsync(a => a.Id == auditId, cancellationToken);

        if (audit is not { IsRunning: true })
        {
            LogIgnored(@event.AuditId);
            return;
        }

        MetricsPacket? packet = await dbContext.Set<MetricsPacket>()
            .AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == audit.PacketId, cancellationToken);
        IReadOnlyList<MetricEntry> entries = packet is null ? [] : packet.Entries;

        MappedVerdict mapped = RetrospectiveVerdictMapper.Map(@event, audit.Input);
        foreach (IntakeDrop drop in mapped.Drops)
        {
            LogDropped(drop.Subject, drop.ReasonToken, drop.Detail);
        }

        await using IDbContextTransaction? transaction = dbContext.Database.CurrentTransaction is null
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;

        IntakeResult result = await intake.TakeInAsync(
            ImprovementRole.Retrospective,
            @event.WorkerRunId.Value,
            mapped.Verdict,
            entries,
            audit.Input.SuggestionIds.Select(SuggestionId.From).ToHashSet(),
            cancellationToken);

        int reverts = result.Raised.Count(s => s.RevertOf is not null);
        audit.Complete(
            @event.WorkerRunId.Value,
            @event.Commit,
            @event.Summary,
            [.. @event.Friction.Select(item => new AuditFriction(item.Category, item.Note))],
            new AuditCounts(
                New: result.Raised.Count - reverts,
                Resighted: result.CitationsKept,
                Withdrawn: result.WithdrawalsKept,
                Reverts: reverts,
                Dropped: mapped.Drops.Count + result.Drops.Count + @event.DroppedByPathCheck),
            @event.CompletedAt);

        await dbContext.SaveChangesAsync(cancellationToken);

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        await updates.BroadcastAsync(audit, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Ignored the completion of audit {AuditId}: it does not exist or has already ended")]
    private partial void LogIgnored(Guid auditId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Dropped {Subject} of a retrospective verdict: {Reason} ({Detail})")]
    private partial void LogDropped(string subject, string reason, string detail);
}
