using System.Text;

using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Packet;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Retrospectives;

/// <summary>Reads a running audit's input as it was fixed when the audit opened.</summary>
internal sealed class RetrospectiveInputQueries(DbContext dbContext) : IRetrospectiveInputQueries
{
    public async Task<RetrospectiveInput?> GetRetrospectiveInputAsync(Guid auditId, CancellationToken cancellationToken)
    {
        AuditId id = AuditId.From(auditId);
        Audit? audit = await dbContext.Set<Audit>()
            .AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == id, cancellationToken);

        if (audit is not { IsRunning: true })
        {
            return null;
        }

        MetricsPacket? packet = await dbContext.Set<MetricsPacket>()
            .AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == audit.PacketId, cancellationToken);

        if (packet is null)
        {
            return null;
        }

        AuditInput input = audit.Input;
        RetrospectiveSource source = input.SourceRepositoryId is { } repositoryId
            ? new RetrospectiveSource.Repository(repositoryId)
            : new RetrospectiveSource.Unavailable(input.SourceUnavailableReason ?? SourceUnavailableReasons.RepositoryUnset);

        return new RetrospectiveInput(
            auditId,
            Encoding.UTF8.GetString(packet.ToJson()),
            input.SuggestionsJson,
            input.RepositoriesJson,
            input.TrackRecordJson,
            input.FrictionJson,
            source);
    }
}
