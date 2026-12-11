using Foundry.Modules.Workers.Contracts.Queries;

namespace Foundry.Testing;

/// <summary>In-memory <see cref="IPendingPostmortemQueries"/> returning the post-mortems passed to <see cref="Wait"/>.</summary>
public sealed class StubPendingPostmortemQueries : IPendingPostmortemQueries
{
    private readonly List<WaitingPostmortem> _waiting = [];

    public void Wait(Guid issueId, DateTimeOffset requestedAt) => _waiting.Add(new WaitingPostmortem(issueId, requestedAt));

    public Task<IReadOnlyList<WaitingPostmortem>> GetWaitingPostmortemsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<WaitingPostmortem>>([.. _waiting]);
}
