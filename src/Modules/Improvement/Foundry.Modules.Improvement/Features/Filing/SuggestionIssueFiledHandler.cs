using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Suggestions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Filing;

/// <summary>Moves the suggestion whose issue Monitoring filed to issue created, with the issue's number and URL.</summary>
[IntegrationEventHandlerIdentity("Improvement.SuggestionIssueFiled")]
internal sealed partial class SuggestionIssueFiledHandler(
    DbContext dbContext,
    SuggestionUpdates updates,
    TimeProvider timeProvider,
    ILogger<SuggestionIssueFiledHandler> logger) : IIntegrationEventHandler<SuggestionIssueFiled>
{
    public async Task HandleAsync(SuggestionIssueFiled @event, CancellationToken cancellationToken)
    {
        SuggestionId id = SuggestionId.From(@event.SuggestionId);
        Suggestion? suggestion = await dbContext.Set<Suggestion>().SingleOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (suggestion is null
            || !suggestion.MarkIssueCreated(@event.IssueNumber, @event.IssueUrl, @event.TriggerLabelApplied, timeProvider.GetUtcNow()))
        {
            LogNotRecorded(@event.SuggestionId, @event.IssueUrl);
            return;
        }

        await updates.SaveAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Issue {IssueUrl} was filed for suggestion {SuggestionId}, but the suggestion is gone or no longer open")]
    private partial void LogNotRecorded(Guid suggestionId, string issueUrl);
}
