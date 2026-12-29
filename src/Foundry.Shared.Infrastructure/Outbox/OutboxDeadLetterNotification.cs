using Foundry.Shared;

namespace Foundry.Shared.Infrastructure.Outbox;

/// <summary>The dashboard banner for dead letters, built here so the relay, the status endpoint and the actions agree.</summary>
public static class OutboxDeadLetterNotification
{
    public const string Category = "dead-letters";

    private const int NamedTypes = 3;

    /// <returns>The banner text, or <see langword="null"/> when no dead letter exists.</returns>
    public static string? Message(IReadOnlyList<OutboxDeadLetterCount> counts)
    {
        List<(string Name, int Count)> byShortName =
        [
            .. counts
                .GroupBy(c => ShortName(c.EventType), StringComparer.Ordinal)
                .Select(g => (Name: g.Key, Count: g.Sum(c => c.Count)))
                .OrderByDescending(g => g.Count)
                .ThenBy(g => g.Name, StringComparer.Ordinal),
        ];

        int total = byShortName.Sum(g => g.Count);

        if (total == 0)
        {
            return null;
        }

        string events = total == 1 ? "1 internal event" : $"{total} internal events";
        string named = string.Join(", ", byShortName.Take(NamedTypes).Select(g => $"{g.Name} ({g.Count})"));
        int more = byShortName.Count - NamedTypes;
        string overflow = more switch
        {
            <= 0 => string.Empty,
            1 => " and 1 more type",
            _ => $" and {more} more types",
        };

        return $"{events} could not be delivered: {named}{overflow}.";
    }

    public static SystemNotification Notification(IReadOnlyList<OutboxDeadLetterCount> counts)
    {
        string? message = Message(counts);
        return new SystemNotification(Category, message is not null, message ?? string.Empty);
    }

    private static string ShortName(string eventType)
    {
        int separator = eventType.LastIndexOfAny(['.', '+']);
        return separator < 0 ? eventType : eventType[(separator + 1)..];
    }
}
