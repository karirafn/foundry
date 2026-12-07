using Foundry.Modules.Improvement.Contracts;

using Microsoft.AspNetCore.SignalR;

namespace Foundry.WebApi.Hubs;

internal sealed class SignalRAuditBroadcaster(IHubContext<SuggestionHub> hubContext) : IAuditBroadcaster
{
    private const string AuditUpdatedMethod = "AuditUpdated";

    public Task BroadcastAsync(AuditSnapshot snapshot, CancellationToken cancellationToken)
        => hubContext.Clients.All.SendAsync(AuditUpdatedMethod, snapshot, cancellationToken);
}
