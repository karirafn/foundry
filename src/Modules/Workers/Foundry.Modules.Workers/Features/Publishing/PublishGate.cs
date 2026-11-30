using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.Publishing;

/// <summary>
/// Answers, for one publishing tick, whether a run's repository can publish now. A repository on a paused provider host
/// (#885), or one Monitoring reports a <see cref="PublishHold"/> for, holds its runs' publishes, so neither an outage nor
/// an unusable token spends a run's publish attempts. The pause state is read once per tick and each repository's
/// readiness at most once per tick.
/// </summary>
internal sealed class PublishGate
{
    private readonly IReadOnlyList<PausedHost> _pausedHosts;
    private readonly IRepositoryDispatchQueries _repositoryDispatchQueries;
    private readonly Dictionary<MonitoredRepositoryId, RepositoryPublishReadiness?> _readinessByRepository = [];

    private PublishGate(IReadOnlyList<PausedHost> pausedHosts, IRepositoryDispatchQueries repositoryDispatchQueries)
    {
        _pausedHosts = pausedHosts;
        _repositoryDispatchQueries = repositoryDispatchQueries;
    }

    public static async Task<PublishGate> ReadAsync(
        IDispatchPauseQueries dispatchPauseQueries,
        IRepositoryDispatchQueries repositoryDispatchQueries,
        CancellationToken cancellationToken)
    {
        DispatchPauseState pauseState = await dispatchPauseQueries.GetDispatchPauseStateAsync(cancellationToken);
        return new PublishGate(pauseState.PausedHosts, repositoryDispatchQueries);
    }

    public async Task<bool> IsHeldAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
        await HeldByAsync(repositoryId, cancellationToken) is not null;

    /// <summary>
    /// What holds <paramref name="repositoryId"/>'s publishes, a host pause first; <see langword="null"/> when nothing
    /// does. A repository that no longer resolves is not held: its publish fails on its own.
    /// </summary>
    public async Task<PublishHeldBy?> HeldByAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken)
    {
        if (await ReadinessAsync(repositoryId, cancellationToken) is not { } readiness)
        {
            return null;
        }

        if (IsPaused(readiness.Host))
        {
            return PublishHeldBy.HostPaused;
        }

        return readiness.Hold switch
        {
            PublishHold.None => null,
            PublishHold.TokenUnusable => PublishHeldBy.TokenUnusable,
            PublishHold.WriteAccessRefused => PublishHeldBy.WriteAccessRefused,
            PublishHold.WriteAccessDenied => PublishHeldBy.WriteAccessDenied,
            _ => throw new ArgumentOutOfRangeException(nameof(repositoryId), readiness.Hold, "Unknown publish hold."),
        };
    }

    /// <summary>
    /// Whether <paramref name="repositoryId"/>'s host is paused, ignoring its token and write probe: a branch rebase
    /// waits only for a host outage, and fails on its own for an unusable token.
    /// </summary>
    public async Task<bool> IsHostPausedAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken)
    {
        if (_pausedHosts.Count == 0)
        {
            return false;
        }

        return await ReadinessAsync(repositoryId, cancellationToken) is { } readiness && IsPaused(readiness.Host);
    }

    private bool IsPaused(string host) =>
        _pausedHosts.Any(pause => string.Equals(pause.Host, host, StringComparison.OrdinalIgnoreCase));

    private async Task<RepositoryPublishReadiness?> ReadinessAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        if (_readinessByRepository.TryGetValue(repositoryId, out RepositoryPublishReadiness? known))
        {
            return known;
        }

        RepositoryPublishReadiness? readiness = await _repositoryDispatchQueries.GetPublishReadinessAsync(
            repositoryId,
            cancellationToken);
        _readinessByRepository[repositoryId] = readiness;
        return readiness;
    }
}
