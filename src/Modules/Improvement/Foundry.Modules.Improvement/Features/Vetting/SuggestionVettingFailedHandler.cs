using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Suggestions;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Vetting;

/// <summary>
/// Records a failed vetting run against the suggestion's attempt budget. A failure for a suggestion that is missing, no
/// longer in vetting, or awaiting another request is ignored.
/// </summary>
[IntegrationEventHandlerIdentity("Improvement.SuggestionVettingFailed")]
internal sealed partial class SuggestionVettingFailedHandler(
    DbContext dbContext,
    SuggestionUpdates updates,
    IIntegrationEventDispatcher integrationEventDispatcher,
    ILogger<SuggestionVettingFailedHandler> logger) : IIntegrationEventHandler<SuggestionVettingFailed>
{
    public async Task HandleAsync(SuggestionVettingFailed @event, CancellationToken cancellationToken)
    {
        SuggestionId id = SuggestionId.From(@event.SuggestionId);
        Suggestion? suggestion = await dbContext.Set<Suggestion>().SingleOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (suggestion is null || !suggestion.RecordVettingFailed(@event.VettingId, @event.Category, @event.Reason, @event.IsHold))
        {
            LogIgnored(@event.SuggestionId, @event.VettingId, @event.Category);
            return;
        }

        await integrationEventDispatcher.DispatchAsync(suggestion.IntegrationEvents, cancellationToken);
        suggestion.ClearIntegrationEvents();
        await updates.SaveAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Ignored the {Category} vetting failure for suggestion {SuggestionId} (request {VettingId}): it does not exist or does not await that request")]
    private partial void LogIgnored(Guid suggestionId, Guid vettingId, string category);
}
