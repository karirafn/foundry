using Foundry.Modules.Improvement.Contracts;

using Microsoft.AspNetCore.SignalR;

namespace Foundry.WebApi.Hubs;

internal sealed class SignalRSuggestionBroadcaster(IHubContext<SuggestionHub> hubContext) : ISuggestionBroadcaster
{
    private const string SuggestionUpdatedMethod = "SuggestionUpdated";

    public Task BroadcastAsync(SuggestionSummary summary, CancellationToken cancellationToken)
        => hubContext.Clients.All.SendAsync(SuggestionUpdatedMethod, summary, cancellationToken);
}
