using Foundry.Modules.Improvement.Domain.Postmortems;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Postmortems;

/// <summary>Ends the postmortem record as failed with its run's failure category.</summary>
[IntegrationEventHandlerIdentity("Improvement.PostmortemRunFailed")]
internal sealed partial class PostmortemRunFailedHandler(
    PostmortemRecords records,
    ILogger<PostmortemRunFailedHandler> logger) : IIntegrationEventHandler<PostmortemRunFailed>
{
    public async Task HandleAsync(PostmortemRunFailed @event, CancellationToken cancellationToken)
    {
        Guid runId = @event.WorkerRunId.Value;
        Postmortem? postmortem = await records.FindForRunAsync(@event.IssueId, runId, cancellationToken);

        if (postmortem is null || !postmortem.Fail(runId, @event.Category))
        {
            LogIgnored(@event.Category, runId, @event.IssueId);
            return;
        }

        await records.SaveAsync(postmortem, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Ignored the {Category} failure of postmortem run {WorkerRunId} for issue {IssueId}: its record does not exist or has ended")]
    private partial void LogIgnored(string category, Guid workerRunId, Guid issueId);
}
