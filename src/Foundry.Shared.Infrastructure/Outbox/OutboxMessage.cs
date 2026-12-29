using System.Text.Json;

using Foundry.Shared;

namespace Foundry.Shared.Infrastructure.Outbox;

public sealed class OutboxMessage
{
    private OutboxMessage()
    {
    }

    public Guid Id { get; private set; }

    public string Type { get; private set; } = string.Empty;

    public string Payload { get; private set; } = string.Empty;

    public DateTimeOffset OccurredAt { get; private set; }

    public int Attempts { get; private set; }

    public DateTimeOffset? ProcessedAt { get; private set; }

    public string? Error { get; private set; }

    /// <summary>
    /// When the relay may try the row again; null means due at once.
    /// </summary>
    public DateTimeOffset? NextAttemptAt { get; private set; }

    public static OutboxMessage Create(IIntegrationEvent @event, DateTimeOffset now)
    {
        System.Type eventType = @event.GetType();

        return new OutboxMessage
        {
            Id = Guid.NewGuid(),
            Type = eventType.AssemblyQualifiedName!,
            Payload = JsonSerializer.Serialize(@event, eventType, OutboxSerializerOptions.Default),
            OccurredAt = now,
            Attempts = 0,
            ProcessedAt = null,
            Error = null,
        };
    }

    public void MarkPublished(DateTimeOffset now)
    {
        ProcessedAt = now;
    }

    internal void RecordFailure(string error, DateTimeOffset now, OutboxOptions options)
    {
        Attempts++;
        Error = error.Length > MaxErrorLength ? error[..MaxErrorLength] : error;
        NextAttemptAt = now + RetryDelay(Attempts, options);
    }

    /// <summary>Gives a dead letter its attempts back; the last error stays until the next attempt replaces it.</summary>
    internal void Replay()
    {
        Attempts = 0;
        NextAttemptAt = null;
    }

    private static TimeSpan RetryDelay(int attempts, OutboxOptions options)
    {
        double doublings = Math.Pow(2, attempts - 1);

        return options.RetryBaseDelay.Ticks * doublings >= options.RetryMaxDelay.Ticks
            ? options.RetryMaxDelay
            : TimeSpan.FromTicks((long)(options.RetryBaseDelay.Ticks * doublings));
    }

    private const int MaxErrorLength = 2000;
}
