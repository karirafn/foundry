namespace Foundry.Modules.Monitoring.Contracts.Queries;

/// <summary>
/// The webhook reliability figures the improvement roles cite, computed from the recorded Missed Changes. Every window
/// is half-open: it holds <c>from</c> and excludes <c>to</c>.
/// </summary>
public interface IWebhookMetricsQueries
{
    /// <summary>
    /// How many Missed Changes each repository had in each category in the window. A missed change found in several
    /// categories counts once in each. A repository and category with no missed change has no entry, so absence makes
    /// no claim about the webhook's health. Missed changes are kept for 90 days and leave with their repository.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="to"/> is not after <paramref name="from"/>.</exception>
    Task<IReadOnlyList<MissedWebhookChangeCount>> GetMissedWebhookChangesAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);
}
