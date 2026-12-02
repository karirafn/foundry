using Foundry.Modules.Issues.Contracts;

namespace Foundry.Modules.Issues.Features.Claiming;

internal sealed class DispatchQueueQueries(DispatchableRepositories dispatchableRepositories) : IDispatchQueueQueries
{
    public async Task<bool> HasDispatchCandidateAsync(CancellationToken cancellationToken) =>
        await dispatchableRepositories.ResolveAsync(cancellationToken) is DispatchableRepositoriesOutcome.Dispatchable;
}
