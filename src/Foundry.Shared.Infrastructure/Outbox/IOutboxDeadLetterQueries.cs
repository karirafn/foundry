namespace Foundry.Shared.Infrastructure.Outbox;

/// <summary>Reads the outbox messages the relay gave up on, so another module can report them without reading the table.</summary>
public interface IOutboxDeadLetterQueries
{
    /// <summary>
    /// Counts the dead-lettered messages that exist at the time of the call, by event type: unprocessed messages whose
    /// delivery failed the relay's maximum attempts. A replay or discard lowers the count; no window applies.
    /// </summary>
    Task<IReadOnlyList<OutboxDeadLetterCount>> GetDeadLetterCountsAsync(CancellationToken cancellationToken);
}

/// <param name="EventType">The event's namespace-qualified type name, without its assembly.</param>
public sealed record OutboxDeadLetterCount(string EventType, int Count);
