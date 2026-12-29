namespace Foundry.Shared.Infrastructure.Outbox;

/// <summary>Acts on every dead letter at once: the rows <see cref="IOutboxDeadLetterQueries"/> counts.</summary>
public interface IOutboxDeadLetterCommands
{
    /// <summary>
    /// Makes every dead letter due again with no attempts used, so the relay delivers it on its next tick.
    /// </summary>
    /// <returns>The number of rows replayed.</returns>
    Task<int> ReplayAsync(CancellationToken cancellationToken);

    /// <summary>Deletes every dead letter, logging each one without its payload.</summary>
    /// <returns>The number of rows deleted.</returns>
    Task<int> DiscardAsync(CancellationToken cancellationToken);
}
