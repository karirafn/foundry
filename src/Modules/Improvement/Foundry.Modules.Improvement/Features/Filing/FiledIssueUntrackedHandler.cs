using Foundry.Modules.Improvement.Features.Suggestions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Filing;

/// <summary>
/// A filed issue closed while it rested (queued or in triage) is untracked with no Issues event, so its suggestion moves
/// to closed-unmerged here.
/// </summary>
[IntegrationEventHandlerIdentity("Improvement.FiledIssueUntracked")]
internal sealed class FiledIssueUntrackedHandler(
    DbContext dbContext,
    SuggestionUpdates updates,
    TimeProvider timeProvider) : IIntegrationEventHandler<ProviderIssueUntracked>
{
    public Task HandleAsync(ProviderIssueUntracked @event, CancellationToken cancellationToken) =>
        FiledIssueClosure.CloseUnmergedAsync(
            dbContext,
            updates,
            @event.RepositoryId,
            @event.IssueNumber,
            timeProvider.GetUtcNow(),
            cancellationToken);
}
