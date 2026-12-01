using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.Polling;

namespace Foundry.Modules.Monitoring.Domain.Entities;

/// <summary>
/// One Missed Change a scheduled poll found while the repository's webhook was <c>Active</c> or <c>Silent</c>
/// (ADR 0085): the categories no delivery announced and when the poll found them. Kept for
/// <see cref="Features.Webhooks.MissedChanges.MissedWebhookChangeRetentionService.RetentionPeriod"/>.
/// </summary>
internal sealed class MissedWebhookChange
{
    // Private parameterless constructor for EF Core materialization.
    private MissedWebhookChange()
    {
    }

    public Guid Id { get; private set; }

    public MonitoredRepositoryId MonitoredRepositoryId { get; private set; }

    public PollChanges Categories { get; private set; }

    public DateTimeOffset DetectedAt { get; private set; }

    /// <exception cref="ArgumentException"><paramref name="categories"/> is <see cref="PollChanges.None"/>.</exception>
    public static MissedWebhookChange Record(
        MonitoredRepositoryId repositoryId,
        PollChanges categories,
        DateTimeOffset detectedAt)
    {
        if (categories == PollChanges.None)
        {
            throw new ArgumentException("A missed change has at least one category.", nameof(categories));
        }

        return new MissedWebhookChange
        {
            Id = Guid.CreateVersion7(),
            MonitoredRepositoryId = repositoryId,
            Categories = categories,
            DetectedAt = detectedAt,
        };
    }
}
