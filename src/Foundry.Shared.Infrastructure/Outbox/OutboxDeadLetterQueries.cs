using Microsoft.EntityFrameworkCore;

namespace Foundry.Shared.Infrastructure.Outbox;

/// <summary>
/// A dead letter is a row the relay never picks up again: unpublished with its attempts exhausted
/// (<see cref="OutboxOptions.MaxAttempts"/>). A row waiting for its next attempt is not a dead letter.
/// </summary>
internal sealed class OutboxDeadLetterQueries(DbContext dbContext, OutboxOptions options) : IOutboxDeadLetterQueries
{
    public async Task<IReadOnlyList<OutboxDeadLetterCount>> GetDeadLetterCountsAsync(CancellationToken cancellationToken)
    {
        int maxAttempts = options.MaxAttempts;

        List<OutboxDeadLetterCount> byStoredType = await dbContext.Set<OutboxMessage>()
            .AsNoTracking()
            .Where(m => m.ProcessedAt == null && m.Attempts >= maxAttempts)
            .GroupBy(m => m.Type)
            .Select(g => new OutboxDeadLetterCount(g.Key, g.Count()))
            .ToListAsync(cancellationToken);

        // The stored type is assembly-qualified, so two assembly versions of one event type merge here.
        return
        [
            .. byStoredType
                .GroupBy(r => FullName(r.EventType), StringComparer.Ordinal)
                .Select(g => new OutboxDeadLetterCount(g.Key, g.Sum(r => r.Count))),
        ];
    }

    private static string FullName(string assemblyQualifiedName)
    {
        int comma = assemblyQualifiedName.IndexOf(',', StringComparison.Ordinal);
        return (comma < 0 ? assemblyQualifiedName : assemblyQualifiedName[..comma]).Trim();
    }
}
