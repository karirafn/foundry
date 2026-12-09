using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class BugFixFollowUp : MetricsPacketBuilderFixture
{
    private readonly MonitoredRepositoryId _repositoryId = MonitoredRepositoryId.New();

    [Fact]
    public async Task ThePacketReadsMergesCompletedUpToOnePeriodBeforeTheWindowWithTheirFixes()
    {
        // Arrange
        IssueId merge = Merge(WindowStart.AddDays(-10), kind: null);
        Merge(WindowStart.AddDays(-5), MergedIssue.BugKind);

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry total = Entry(packet, "improvement.bug_fix_follow_up.all");
        total.ShouldSatisfyAllConditions(
            () => (total.Value, total.Denominator).ShouldBe((1m, 2m)),
            () => total.IssueIds.ShouldBe([merge.Value]));
        Entry(packet, $"improvement.bug_fix_follow_up.{_repositoryId.Value}").Value.ShouldBe(1m);
    }

    [Fact]
    public async Task PullRequestSizeStillCountsOnlyMergesCompletedInTheWindow()
    {
        // Arrange
        Merge(WindowStart.AddDays(-10), kind: null);
        Merge(WindowStart.AddDays(1), kind: null);

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        Entry(packet, "improvement.pull_request_size.p50").Denominator.ShouldBe(1m);
    }

    private IssueId Merge(DateTimeOffset completedAt, string? kind)
    {
        IssueId issueId = IssueId.New();
        Issues.Merged.Add(new MergedIssue(issueId, _repositoryId, completedAt, kind));
        Workers.ReviewedChanges.Add(new ReviewedChange(
            issueId.Value,
            WorkerRunId.New(),
            completedAt.AddHours(-1),
            [new ReviewedPath("src/a.cs", ReviewedPathStatus.Modified, ReviewedPathClass.Production)],
            [new ReviewedLineRange("src/a.cs", 1, 3, ReviewedPathClass.Production)]));
        return issueId;
    }
}
