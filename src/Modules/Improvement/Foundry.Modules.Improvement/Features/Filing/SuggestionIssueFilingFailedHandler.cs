using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Suggestions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Filing;

/// <summary>Records why the provider refused a suggestion's issue and clears the pending request.</summary>
[IntegrationEventHandlerIdentity("Improvement.SuggestionIssueFilingFailed")]
internal sealed class SuggestionIssueFilingFailedHandler(DbContext dbContext, SuggestionUpdates updates) : IIntegrationEventHandler<SuggestionIssueFilingFailed>
{
    public async Task HandleAsync(SuggestionIssueFilingFailed @event, CancellationToken cancellationToken)
    {
        SuggestionId id = SuggestionId.From(@event.SuggestionId);
        Suggestion? suggestion = await dbContext.Set<Suggestion>().SingleOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (suggestion?.RecordFilingFailed(@event.Reason) is true)
        {
            await updates.SaveAsync(cancellationToken);
        }
    }
}
