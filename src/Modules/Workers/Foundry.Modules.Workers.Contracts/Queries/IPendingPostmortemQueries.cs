namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>The post-mortems waiting for a free Worker Slot, which the Issues dispatch order ranks with queued work.</summary>
public interface IPendingPostmortemQueries
{
    /// <summary>
    /// Every waiting post-mortem; empty while Self-improvement is switched off, because none may start then.
    /// </summary>
    Task<IReadOnlyList<WaitingPostmortem>> GetWaitingPostmortemsAsync(CancellationToken cancellationToken);
}

public sealed record WaitingPostmortem(Guid IssueId, DateTimeOffset RequestedAt);
