using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.Packet;

namespace Foundry.Modules.Improvement.Domain.Snapshots;

/// <summary>
/// The packet entries that ignore the window and report the state when they are computed: dead letters, settings at
/// default, the track record and every never-used <c>.ever</c> list. A snapshot stores them only as observed inside its
/// bucket's own time range. Entries that read a current setting while computing over the window are not among them.
/// </summary>
internal static class PointInTimeEntries
{
    private const string EverSuffix = ".ever";

    public static bool Contains(string entryId) =>
        entryId == ImprovementMetricIds.OutboxDeadLetters.Id
        || entryId.StartsWith(ImprovementMetricIds.OutboxDeadLetters.Id + ".", StringComparison.Ordinal)
        || entryId == ImprovementMetricIds.SettingsAtDefault.Id
        || entryId == TrackRecord.Definition.Id
        || entryId.EndsWith(EverSuffix, StringComparison.Ordinal);
}
