using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Features.Eligibility;

internal static class RepositoryDomainEvents
{
    /// <summary>
    /// Dispatches and clears the pending domain events of <paramref name="repositories"/>. Call it only after the
    /// save that commits their state, so a handler reads committed state. The events are copied and cleared before
    /// dispatch so a handler touching the same repository neither re-dispatches them nor mutates the list in use.
    /// </summary>
    public static async Task DispatchRepositoryEventsAsync(
        this IDomainEventDispatcher dispatcher,
        IEnumerable<MonitoredRepository> repositories,
        CancellationToken cancellationToken)
    {
        List<IDomainEvent> events = [];
        foreach (MonitoredRepository repository in repositories)
        {
            events.AddRange(repository.DomainEvents);
            repository.ClearDomainEvents();
        }

        await dispatcher.DispatchAsync(events, cancellationToken);
    }
}
