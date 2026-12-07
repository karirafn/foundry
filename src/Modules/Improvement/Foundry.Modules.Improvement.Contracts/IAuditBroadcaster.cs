namespace Foundry.Modules.Improvement.Contracts;

/// <summary>Tells open dashboards that an audit changed status, once the change is saved.</summary>
public interface IAuditBroadcaster
{
    Task BroadcastAsync(AuditSnapshot snapshot, CancellationToken cancellationToken);
}
