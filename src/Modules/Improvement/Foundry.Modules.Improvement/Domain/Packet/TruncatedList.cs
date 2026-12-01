namespace Foundry.Modules.Improvement.Domain.Packet;

/// <summary>
/// An entry list the size cap cut: the entries sharing <see cref="Prefix"/> kept only their highest-value rows, so a role
/// never reads the cut list as complete.
/// </summary>
internal sealed record TruncatedList(string Prefix, int DroppedCount);
