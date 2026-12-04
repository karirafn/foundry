using Foundry.Modules.Improvement.Domain.Postmortems;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Postmortems;

/// <summary>Finds the postmortem record a Workers event is about, and saves a record with the changes it raised.</summary>
internal sealed class PostmortemRecords(DbContext dbContext, IIntegrationEventDispatcher integrationEventDispatcher)
{
    public Task<bool> ExistsForTransitionAsync(Guid transitionId, CancellationToken cancellationToken) =>
        dbContext.Set<Postmortem>().AnyAsync(p => p.TransitionId == transitionId, cancellationToken);

    public Task<Postmortem?> FindByTransitionAsync(Guid transitionId, CancellationToken cancellationToken) =>
        dbContext.Set<Postmortem>().SingleOrDefaultAsync(p => p.TransitionId == transitionId, cancellationToken);

    /// <summary>
    /// The record that names <paramref name="workerRunId"/>; when none does (its claim has not arrived), the issue's latest
    /// record that has not ended.
    /// </summary>
    public async Task<Postmortem?> FindForRunAsync(Guid issueId, Guid workerRunId, CancellationToken cancellationToken)
    {
        Postmortem? named = await dbContext.Set<Postmortem>()
            .FirstOrDefaultAsync(p => p.WorkerRunId == workerRunId, cancellationToken);

        if (named is not null)
        {
            return named;
        }

        // An issue has few records, so the latest open one is picked here.
        List<Postmortem> open = await dbContext.Set<Postmortem>()
            .Where(p => p.IssueId == issueId
                && (p.Status == PostmortemStatus.Requested
                    || p.Status == PostmortemStatus.Claimed
                    || p.Status == PostmortemStatus.Running))
            .ToListAsync(cancellationToken);

        return open.MaxBy(p => p.FinishedAt);
    }

    public void Add(Postmortem postmortem) => dbContext.Set<Postmortem>().Add(postmortem);

    /// <summary>Enqueues the record's raised changes so they commit in the next save.</summary>
    public async Task EnqueueChangesAsync(Postmortem postmortem, CancellationToken cancellationToken)
    {
        await integrationEventDispatcher.DispatchAsync(postmortem.IntegrationEvents, cancellationToken);
        postmortem.ClearIntegrationEvents();
    }

    public async Task SaveAsync(Postmortem postmortem, CancellationToken cancellationToken)
    {
        await EnqueueChangesAsync(postmortem, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
