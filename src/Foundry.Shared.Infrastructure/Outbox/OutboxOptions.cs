namespace Foundry.Shared.Infrastructure.Outbox;

internal sealed record OutboxOptions
{
    public TimeSpan TickInterval { get; init; } = TimeSpan.FromSeconds(2);

    public int BatchSize { get; init; } = 100;

    public int MaxAttempts { get; init; } = 10;

    /// <summary>
    /// The wait after the first failure; it doubles with each further failure up to <see cref="RetryMaxDelay"/>,
    /// so that <see cref="MaxAttempts"/> attempts span about 20 minutes and outlast a short outage.
    /// </summary>
    public TimeSpan RetryBaseDelay { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan RetryMaxDelay { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan RetentionWindow { get; init; } = TimeSpan.FromDays(7);

    public TimeSpan RetentionSweepInterval { get; init; } = TimeSpan.FromHours(1);

    public int InboxPruneBatchSize { get; init; } = 5000;
}
