using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Domain.Vetting;
using Foundry.Modules.Improvement.Features.Suggestions;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Vetting;

/// <summary>
/// Acts on a vetting run's verdict. A verdict for a suggestion that is missing, no longer in vetting, or awaiting another
/// request is ignored, so a duplicate delivery or a verdict that lost to the operator's dismissal changes nothing. A
/// verdict that does not build counts as a failed run.
/// </summary>
[IntegrationEventHandlerIdentity("Improvement.SuggestionVettingCompleted")]
internal sealed partial class SuggestionVettingCompletedHandler(
    DbContext dbContext,
    SuggestionUpdates updates,
    IIntegrationEventDispatcher integrationEventDispatcher,
    ILogger<SuggestionVettingCompletedHandler> logger) : IIntegrationEventHandler<SuggestionVettingCompleted>
{
    public async Task HandleAsync(SuggestionVettingCompleted @event, CancellationToken cancellationToken)
    {
        SuggestionId id = SuggestionId.From(@event.SuggestionId);
        Suggestion? suggestion = await dbContext.Set<Suggestion>().SingleOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (suggestion is null)
        {
            LogIgnored(@event.SuggestionId, @event.VettingId);
            return;
        }

        bool applied = VettingVerdict.Parse(@event.Verdict, @event.Reason, @event.Reworked) switch
        {
            Result<VettingVerdict>.Success verdict =>
                suggestion.ApplyVettingVerdict(@event.VettingId, @event.WorkerRunId, verdict.Value, @event.CompletedAt),
            Result<VettingVerdict>.Failure invalid =>
                suggestion.RecordVettingFailed(@event.VettingId, invalid.Error.Code, $"invalid {invalid.Error.Message}", isHold: false),
            _ => throw new System.Diagnostics.UnreachableException(),
        };

        if (!applied)
        {
            LogIgnored(@event.SuggestionId, @event.VettingId);
            return;
        }

        await integrationEventDispatcher.DispatchAsync(suggestion.IntegrationEvents, cancellationToken);
        suggestion.ClearIntegrationEvents();
        await updates.SaveAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Ignored the vetting verdict for suggestion {SuggestionId} (request {VettingId}): it does not exist or does not await that request")]
    private partial void LogIgnored(Guid suggestionId, Guid vettingId);
}
