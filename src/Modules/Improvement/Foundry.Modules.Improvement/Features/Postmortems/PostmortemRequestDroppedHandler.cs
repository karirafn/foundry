using Foundry.Modules.Improvement.Domain.Postmortems;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Postmortems;

/// <summary>Ends a waiting postmortem's record as skipped when Workers dropped it because its issue was removed.</summary>
[IntegrationEventHandlerIdentity("Improvement.PostmortemRequestDropped")]
internal sealed partial class PostmortemRequestDroppedHandler(
    PostmortemRecords records,
    ILogger<PostmortemRequestDroppedHandler> logger) : IIntegrationEventHandler<PostmortemRequestDropped>
{
    public async Task HandleAsync(PostmortemRequestDropped @event, CancellationToken cancellationToken)
    {
        Postmortem? postmortem = await records.FindByTransitionAsync(@event.TransitionId, cancellationToken);

        if (postmortem is null || !postmortem.Drop())
        {
            LogIgnored(@event.IssueId);
            return;
        }

        await records.SaveAsync(postmortem, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Ignored the dropped postmortem of issue {IssueId}: its record does not exist or has ended")]
    private partial void LogIgnored(Guid issueId);
}
