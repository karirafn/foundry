using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.DockerAvailability;
using Foundry.Modules.Workers.Features.Publishing;
using Foundry.Modules.Workers.Features.Roles;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Workers.Features.Checks;

/// <summary>
/// Answers what holds a queued run by checking the conditions in the order <see cref="ChecksRunDispatcher"/> checks
/// them, so the answer names the condition that keeps the dispatcher from launching it.
/// </summary>
internal sealed class ChecksRunWaitQueries(
    DbContext dbContext,
    IDockerAvailabilityState dockerAvailability,
    IGlobalSettingsQueries globalSettingsQueries,
    IWorkerRoleCatalogStore roleCatalogStore,
    IDispatchPauseQueries dispatchPauseQueries,
    IRepositoryDispatchQueries repositoryDispatchQueries) : IChecksRunWaitQueries
{
    public async Task<ChecksRunWait?> GetWaitAsync(ChecksRunId id, CancellationToken cancellationToken)
    {
        ChecksRun? run = await dbContext.Set<ChecksRun>()
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

        if (run is not { Status: ChecksRunStatus.Queued })
        {
            return null;
        }

        if (!dockerAvailability.IsAvailable)
        {
            return new ChecksRunWait.Docker();
        }

        if (!await ChecksRunDispatcher.IsWorkerImageReadyAsync(globalSettingsQueries, roleCatalogStore, cancellationToken))
        {
            return new ChecksRunWait.WorkerImage();
        }

        PublishGate hostGate = await PublishGate.ReadAsync(dispatchPauseQueries, repositoryDispatchQueries, cancellationToken);

        if (await hostGate.IsHostPausedAsync(run.RepositoryId, cancellationToken))
        {
            return new ChecksRunWait.ProviderHost();
        }

        List<ChecksRun> others = await dbContext.Set<ChecksRun>()
            .AsNoTracking()
            .Where(r => r.Id != id && r.Status != ChecksRunStatus.Finished)
            .ToListAsync(cancellationToken);

        if (others.FirstOrDefault(r => r.Status == ChecksRunStatus.Running) is { } running)
        {
            return new ChecksRunWait.ChecksRun(running.RepositoryId.Value, running.IssueNumber);
        }

        foreach (ChecksRun ahead in others.Where(r => r.RequestedAt < run.RequestedAt).OrderBy(r => r.RequestedAt))
        {
            if (!await hostGate.IsHostPausedAsync(ahead.RepositoryId, cancellationToken))
            {
                return new ChecksRunWait.ChecksRun(ahead.RepositoryId.Value, ahead.IssueNumber);
            }
        }

        return new ChecksRunWait.StartingShortly();
    }
}
