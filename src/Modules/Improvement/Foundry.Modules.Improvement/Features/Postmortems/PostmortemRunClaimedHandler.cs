using Foundry.Modules.Improvement.Domain.Postmortems;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Postmortems;

/// <summary>Moves the postmortem record to claimed when its run takes a Worker Slot.</summary>
[IntegrationEventHandlerIdentity("Improvement.PostmortemRunClaimed")]
internal sealed partial class PostmortemRunClaimedHandler(
    PostmortemRecords records,
    ILogger<PostmortemRunClaimedHandler> logger) : IIntegrationEventHandler<PostmortemRunClaimed>
{
    public async Task HandleAsync(PostmortemRunClaimed @event, CancellationToken cancellationToken)
    {
        Postmortem? postmortem = await records.FindByTransitionAsync(@event.TransitionId, cancellationToken);

        if (postmortem is null || !postmortem.Claim(@event.WorkerRunId.Value))
        {
            LogIgnored(@event.WorkerRunId.Value, @event.IssueId);
            return;
        }

        await records.SaveAsync(postmortem, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Ignored the claim of postmortem run {WorkerRunId} for issue {IssueId}: its record does not exist or has moved past it")]
    private partial void LogIgnored(Guid workerRunId, Guid issueId);
}
