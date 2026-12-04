using Foundry.Modules.Improvement.Domain.Postmortems;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Postmortems;

/// <summary>Moves the postmortem record to running when its run starts its container.</summary>
[IntegrationEventHandlerIdentity("Improvement.PostmortemRunStarted")]
internal sealed partial class PostmortemRunStartedHandler(
    PostmortemRecords records,
    ILogger<PostmortemRunStartedHandler> logger) : IIntegrationEventHandler<PostmortemRunStarted>
{
    public async Task HandleAsync(PostmortemRunStarted @event, CancellationToken cancellationToken)
    {
        Guid runId = @event.WorkerRunId.Value;
        Postmortem? postmortem = await records.FindForRunAsync(@event.IssueId, runId, cancellationToken);

        if (postmortem is null || !postmortem.Start(runId))
        {
            LogIgnored(runId, @event.IssueId);
            return;
        }

        await records.SaveAsync(postmortem, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Ignored the start of postmortem run {WorkerRunId} for issue {IssueId}: its record does not exist or has moved past it")]
    private partial void LogIgnored(Guid workerRunId, Guid issueId);
}
