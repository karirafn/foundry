using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Shared.Infrastructure.Outbox;

internal sealed class OutboxDeadLetterCommands(
    DbContext dbContext,
    OutboxOptions options,
    ILogger<OutboxDeadLetterCommands> logger) : IOutboxDeadLetterCommands
{
    public async Task<int> ReplayAsync(CancellationToken cancellationToken)
    {
        List<OutboxMessage> deadLetters = await dbContext.DeadLetters(options.MaxAttempts).ToListAsync(cancellationToken);

        foreach (OutboxMessage message in deadLetters)
        {
            message.Replay();
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return deadLetters.Count;
    }

    public async Task<int> DiscardAsync(CancellationToken cancellationToken)
    {
        // The payload is never read: it can carry what the event was about, and the log keeps only what identifies it.
        List<DiscardedDeadLetter> deadLetters = await dbContext.DeadLetters(options.MaxAttempts)
            .AsNoTracking()
            .Select(m => new DiscardedDeadLetter(m.Id, m.Type, m.OccurredAt, m.Error))
            .ToListAsync(cancellationToken);

        foreach (DiscardedDeadLetter deadLetter in deadLetters)
        {
            logger.LogWarning(
                "Discarding undelivered outbox message {MessageId} of type {Type}, occurred at {OccurredAt:O}; its last error: {Error}",
                deadLetter.Id,
                deadLetter.Type,
                deadLetter.OccurredAt,
                deadLetter.Error);
        }

        List<Guid> ids = [.. deadLetters.Select(d => d.Id)];

        // Still restricted to dead letters, so a row a concurrent replay made due again is not deleted.
        return await dbContext.DeadLetters(options.MaxAttempts)
            .Where(m => ids.Contains(m.Id))
            .ExecuteDeleteAsync(cancellationToken);
    }

    private sealed record DiscardedDeadLetter(Guid Id, string Type, DateTimeOffset OccurredAt, string? Error);
}
