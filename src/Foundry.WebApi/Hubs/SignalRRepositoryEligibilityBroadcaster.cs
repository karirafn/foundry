using Foundry.Modules.Monitoring.Contracts;

using Microsoft.AspNetCore.SignalR;

namespace Foundry.WebApi.Hubs;

internal sealed class SignalRRepositoryEligibilityBroadcaster(IHubContext<SystemNotificationHub> hubContext)
    : IRepositoryEligibilityBroadcaster
{
    private const string RepositoryEligibilityChangedMethod = "RepositoryEligibilityChanged";

    public Task RepositoryEligibilityChangedAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken)
        => hubContext.Clients.All.SendAsync(
            RepositoryEligibilityChangedMethod,
            new RepositoryEligibilityChangedMessage(repositoryId.Value),
            cancellationToken);

    private sealed record RepositoryEligibilityChangedMessage(Guid RepositoryId);
}
