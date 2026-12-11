namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>
/// The stretch one run held a Worker Slot: from its claim (<paramref name="CreatedAt"/>) to its container stop
/// (<paramref name="ExitedAt"/>).
/// </summary>
public sealed record SlotSpan(Guid RunId, DateTimeOffset CreatedAt, DateTimeOffset ExitedAt);
