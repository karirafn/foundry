using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

namespace Foundry.Modules.Improvement.Features.Packet.MergedWork;

/// <summary>
/// Measures each merged issue (Issues) by the lines its latest review saw added (Workers), and reports the share of
/// merged pull requests that add production lines and no test line, per repository, and the pull request size at p50
/// and p90 across repositories and at p90 per repository (ADR 0132).
/// </summary>
internal static class PullRequestSizeComposer
{
    private static readonly int[] Percentiles = [50, 90];

    public static IReadOnlyList<MetricEntry> Compose(IReadOnlyList<MergedIssue> merged, IReadOnlyList<ReviewedChange> changes)
    {
        Dictionary<Guid, ReviewedChange> changeByIssue = changes.ToDictionary(change => change.IssueId);
        List<Measured> measured =
        [
            .. merged
                .OrderByDescending(issue => issue.CompletedAt)
                .Select(issue => Measured.Of(issue, changeByIssue.GetValueOrDefault(issue.IssueId.Value))),
        ];

        List<MetricEntry> entries = [];
        foreach (int percentile in Percentiles)
        {
            entries.Add(SizeEntry(ImprovementMetricIds.PullRequestSize(percentile), percentile, measured, repositoryId: null));
        }

        foreach (IGrouping<MonitoredRepositoryId, Measured> repository in measured.GroupBy(m => m.Issue.MonitoredRepositoryId))
        {
            List<Measured> inRepository = [.. repository];
            entries.Add(NoTestLinesEntry(repository.Key, inRepository));
            entries.Add(SizeEntry(ImprovementMetricIds.PullRequestSizeP90(repository.Key), 90, inRepository, repository.Key));
        }

        return entries;
    }

    private static MetricEntry NoTestLinesEntry(MonitoredRepositoryId repositoryId, List<Measured> measured)
    {
        List<Measured> withProduction = [.. measured.Where(m => m.ProductionLines >= 1)];
        List<Measured> withoutTests = [.. withProduction.Where(m => m.TestLines == 0)];
        PacketEntryDefinition definition = ImprovementMetricIds.NoTestLines(repositoryId);

        return MetricsPacketBuilder.Entry(
            definition.Id,
            definition.Family,
            withoutTests.Count,
            withProduction.Count,
            issueIds: IssueIds(withoutTests),
            repositoryId: repositoryId,
            unknownCount: measured.Count(m => !m.IsKnown),
            direction: definition.Direction);
    }

    private static MetricEntry SizeEntry(
        PacketEntryDefinition definition,
        int percentile,
        List<Measured> measured,
        MonitoredRepositoryId? repositoryId)
    {
        List<Measured> known = [.. measured.Where(m => m.IsKnown)];
        List<decimal> sizes = [.. known.Select(m => (decimal)(m.ProductionLines!.Value + m.TestLines!.Value)).Order()];

        return MetricsPacketBuilder.Entry(
            definition.Id,
            definition.Family,
            NearestRank(sizes, percentile),
            known.Count,
            issueIds: IssueIds(known),
            repositoryId: repositoryId,
            unknownCount: measured.Count - known.Count,
            direction: definition.Direction);
    }

    private static List<Guid> IssueIds(IEnumerable<Measured> measured) =>
        [.. measured.Select(m => m.Issue.IssueId.Value).Take(MetricEntry.MaxIssueIds)];

    private static decimal? NearestRank(List<decimal> sorted, int percentile) =>
        sorted.Count == 0 ? null : sorted[(int)Math.Ceiling(percentile / 100m * sorted.Count) - 1];

    /// <summary>A merged issue with the production and test lines its latest review saw added, or none when it had no review facts.</summary>
    private sealed record Measured(MergedIssue Issue, int? ProductionLines, int? TestLines)
    {
        public bool IsKnown => ProductionLines is not null;

        public static Measured Of(MergedIssue issue, ReviewedChange? change) => change is null
            ? new Measured(issue, null, null)
            : new Measured(
                issue,
                change.AddedLineCount(ReviewedPathClass.Production),
                change.AddedLineCount(ReviewedPathClass.Test));
    }
}
