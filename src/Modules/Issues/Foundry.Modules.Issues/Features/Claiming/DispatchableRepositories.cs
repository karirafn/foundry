using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Issues.Features.Claiming;

/// <summary>
/// The first, read-only stage of dispatch selection: the eligible repositories with queued work or a waiting post-mortem,
/// without the
/// repositories on a paused provider host (<see cref="DispatchPauseState.PausedHosts"/>) and, while the package proxy is
/// paused (<see cref="DispatchPauseState.PackageProxyPause"/>), without the repositories that declare Package Sources.
/// </summary>
internal sealed class DispatchableRepositories(
    DbContext db,
    IRepositoryEligibilityQuery repositoryEligibilityQuery,
    IDispatchPauseQueries dispatchPauseQueries)
{
    public Task<DispatchableRepositoriesOutcome> ResolveAsync(CancellationToken cancellationToken) =>
        ResolveAsync([], cancellationToken);

    /// <param name="postmortemRepositoryIds">The repositories of the finished issues whose post-mortem waits for a slot.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    public async Task<DispatchableRepositoriesOutcome> ResolveAsync(
        IReadOnlyCollection<MonitoredRepositoryId> postmortemRepositoryIds,
        CancellationToken cancellationToken)
    {
        List<MonitoredRepositoryId> queuedRepoIds = (await db.Set<QueuedIssue>()
                .Select(c => c.MonitoredRepositoryId)
                .Distinct()
                .ToListAsync(cancellationToken))
            .Union(postmortemRepositoryIds)
            .ToList();

        if (queuedRepoIds.Count == 0)
        {
            return new DispatchableRepositoriesOutcome.NothingQueued();
        }

        IReadOnlyList<EligibleRepository> allEligibleRepos = await repositoryEligibilityQuery
            .GetEligibleRepositoriesAsync(
                queuedRepoIds.Select(id => id.Value).ToList(),
                cancellationToken);

        if (allEligibleRepos.Count == 0)
        {
            return new DispatchableRepositoriesOutcome.NoEligibleRepositories();
        }

        // A host pause holds every queued kind on its host, and a package-proxy pause every queued kind of a repository
        // that declares Package Sources: they wait in the queue rather than each dispatching into an unreachable
        // endpoint and failing.
        DispatchPauseState pauseState = await dispatchPauseQueries.GetDispatchPauseStateAsync(cancellationToken);
        List<EligibleRepository> eligibleRepos = allEligibleRepos
            .Where(repo => !IsOnPausedHost(repo, pauseState.PausedHosts))
            .Where(repo => pauseState.PackageProxyPause is null || !repo.DeclaresPackageSources)
            .ToList();

        if (eligibleRepos.Count == 0)
        {
            return new DispatchableRepositoriesOutcome.AllPaused(pauseState);
        }

        return new DispatchableRepositoriesOutcome.Dispatchable(eligibleRepos);
    }

    private static bool IsOnPausedHost(EligibleRepository repo, IReadOnlyList<PausedHost> pausedHosts) =>
        pausedHosts.Any(paused => string.Equals(paused.Host, repo.Host, StringComparison.OrdinalIgnoreCase));
}

internal abstract record DispatchableRepositoriesOutcome
{
    private DispatchableRepositoriesOutcome()
    {
    }

    /// <summary>No issue is queued and no post-mortem of the caller's waits.</summary>
    internal sealed record NothingQueued : DispatchableRepositoriesOutcome;

    /// <summary>Issues are queued, but none of their repositories is eligible.</summary>
    internal sealed record NoEligibleRepositories : DispatchableRepositoriesOutcome;

    /// <summary>Every eligible repository with queued work is held by <paramref name="PauseState"/>.</summary>
    internal sealed record AllPaused(DispatchPauseState PauseState) : DispatchableRepositoriesOutcome;

    /// <summary>The eligible, unpaused repositories with queued work; never empty.</summary>
    internal sealed record Dispatchable(IReadOnlyList<EligibleRepository> Repositories) : DispatchableRepositoriesOutcome;
}
