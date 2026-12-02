namespace Foundry.Modules.Improvement.Domain.Audits;

/// <summary>
/// What a completed audit's verdict changed: suggestions raised (<see cref="New"/>, reverts apart), open or merged
/// suggestions it sighted again, suggestions it withdrew, revert proposals kept, and everything dropped on the way.
/// </summary>
internal sealed record AuditCounts(int New, int Resighted, int Withdrawn, int Reverts, int Dropped);
