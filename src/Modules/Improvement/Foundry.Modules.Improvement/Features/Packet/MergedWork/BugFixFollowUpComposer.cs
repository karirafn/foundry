using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

namespace Foundry.Modules.Improvement.Features.Packet.MergedWork;

/// <summary>
/// Links each matured merged issue (Issues) to the later merged bug fixes of its repository by the production paths
/// their latest reviews saw changed (Workers), and reports the share of matured merges a bug fix followed, per
/// repository and in total (ADR 0132).
/// </summary>
internal static class BugFixFollowUpComposer
{
    /// <param name="merged">
    /// The issues merged from <see cref="ImprovementMetricIds.FollowUpPeriod"/> before <paramref name="from"/> up to
    /// <paramref name="to"/>: every merge whose period ends in the window, and every fix that can follow it.
    /// </param>
    public static IReadOnlyList<MetricEntry> Compose(
        DateTimeOffset from,
        DateTimeOffset to,
        IReadOnlyList<MergedIssue> merged,
        IReadOnlyList<ReviewedChange> changes)
    {
        Dictionary<Guid, HashSet<string>> productionPathsByIssue = changes.ToDictionary(
            change => change.IssueId,
            change => change.Paths
                .Where(path => path.Class == ReviewedPathClass.Production)
                .Select(path => path.Path)
                .ToHashSet(StringComparer.Ordinal));

        List<Linked> linked =
        [
            .. merged
                .Where(issue => IsMatured(issue, from, to))
                .OrderByDescending(issue => issue.CompletedAt)
                .Select(issue => new Linked(issue, Link(issue, merged, productionPathsByIssue))),
        ];

        List<MetricEntry> entries = [FollowUpEntry(repositoryId: null, linked)];
        foreach (IGrouping<MonitoredRepositoryId, Linked> repository in linked.GroupBy(l => l.Merge.MonitoredRepositoryId))
        {
            entries.Add(FollowUpEntry(repository.Key, [.. repository]));
        }

        return entries;
    }

    private static bool IsMatured(MergedIssue issue, DateTimeOffset from, DateTimeOffset to)
    {
        DateTimeOffset periodEnd = issue.CompletedAt + ImprovementMetricIds.FollowUpPeriod;
        return periodEnd >= from && periodEnd < to;
    }

    private static FollowUp Link(
        MergedIssue merge,
        IReadOnlyList<MergedIssue> merged,
        Dictionary<Guid, HashSet<string>> productionPathsByIssue)
    {
        if (!productionPathsByIssue.TryGetValue(merge.IssueId.Value, out HashSet<string>? mergePaths))
        {
            return FollowUp.Unknown;
        }

        DateTimeOffset periodEnd = merge.CompletedAt + ImprovementMetricIds.FollowUpPeriod;
        bool candidateUnknown = false;
        // A fix completes strictly after the merge, so a merge is never its own fix.
        foreach (MergedIssue fix in merged.Where(fix => fix.IsBugFix
            && fix.MonitoredRepositoryId == merge.MonitoredRepositoryId
            && fix.CompletedAt > merge.CompletedAt
            && fix.CompletedAt <= periodEnd))
        {
            if (!productionPathsByIssue.TryGetValue(fix.IssueId.Value, out HashSet<string>? fixPaths))
            {
                candidateUnknown = true;
                continue;
            }

            if (mergePaths.Overlaps(fixPaths))
            {
                return FollowUp.Followed;
            }
        }

        return candidateUnknown ? FollowUp.Unknown : FollowUp.None;
    }

    private static MetricEntry FollowUpEntry(MonitoredRepositoryId? repositoryId, List<Linked> linked)
    {
        List<Linked> followed = [.. linked.Where(l => l.FollowUp == FollowUp.Followed)];
        PacketEntryDefinition definition = ImprovementMetricIds.BugFixFollowUp(repositoryId);

        return MetricsPacketBuilder.Entry(
            definition.Id,
            definition.Family,
            followed.Count,
            linked.Count(l => l.FollowUp != FollowUp.Unknown),
            issueIds: [.. followed.Select(l => l.Merge.IssueId.Value).Take(MetricEntry.MaxIssueIds)],
            repositoryId: repositoryId,
            unknownCount: linked.Count(l => l.FollowUp == FollowUp.Unknown),
            direction: definition.Direction);
    }

    private sealed record Linked(MergedIssue Merge, FollowUp FollowUp);

    private enum FollowUp
    {
        /// <summary>No later bug fix shares a production path with the merge, and every candidate fix had review facts.</summary>
        None,

        /// <summary>A later bug fix shares at least one production path with the merge.</summary>
        Followed,

        /// <summary>The merge had no review facts, or no fix with facts shares a path while a candidate fix had none.</summary>
        Unknown,
    }
}
