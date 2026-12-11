using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Packet.Flow;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.FlowTests;

public sealed class Compose
{
    private static readonly DateTimeOffset From = new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset To = From.AddDays(1);
    private static readonly DateTimeOffset Eight = From.AddHours(8);

    private readonly List<IssueFlowFacts> _issues = [];
    private readonly List<DowntimeInterval> _downtime = [];
    private DateTimeOffset _sessionsRecordedSince = From.AddDays(-10);

    [Fact]
    public void DetectionToClaimIsTheSecondsFromDetectionToStart()
    {
        // Arrange
        IssueFlowFacts issue = Issue(detected: Eight, started: Eight.AddSeconds(4));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry p50 = Entry(entries, "issues.detection_to_claim.p50");
        (p50.Value, p50.Denominator, p50.UnknownCount, p50.IssueIds.Single()).ShouldBe((4m, 1m, 0, issue.IssueId.Value));
        Entry(entries, "issues.detection_to_claim.p90").Value.ShouldBe(4m);
    }

    [Fact]
    public void DetectionToClaimLeavesOutDowntimeBeforeTheWindow()
    {
        // Arrange
        Issue(detected: From.AddHours(-10), started: Eight);
        _downtime.Add(new DowntimeInterval(From.AddHours(-8), Eight.AddHours(-1)));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        Entry(entries, "issues.detection_to_claim.p50").Value.ShouldBe(3 * 3600m);
    }

    [Fact]
    public void AnIssueDetectedBeforeTheTransitionLogBeganIsUnknown()
    {
        // Arrange
        Issue(detected: Eight, started: Eight.AddSeconds(4), detectedBeforeLog: true);

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry p50 = Entry(entries, "issues.detection_to_claim.p50");
        (p50.Value, p50.Denominator, p50.UnknownCount).ShouldBe((null, 0m, 1));
    }

    [Fact]
    public void AnIssueDetectedBeforeTheFirstHostSessionIsUnknownNotCountedAsRunning()
    {
        // Arrange
        _sessionsRecordedSince = Eight.AddSeconds(1);
        Issue(detected: Eight, started: Eight.AddSeconds(4));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        Entry(entries, "issues.detection_to_claim.p50").UnknownCount.ShouldBe(1);
    }

    [Fact]
    public void AnUnstartedIssueIsNeitherCountedNorUnknown()
    {
        // Arrange
        Issue(detected: Eight, started: null);

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry p50 = Entry(entries, "issues.detection_to_claim.p50");
        (p50.Denominator, p50.UnknownCount).ShouldBe((0m, 0));
    }

    [Fact]
    public void StartToFinishIsTheRunningSecondsFromStartToCompletionNearestRank()
    {
        // Arrange
        Issue(detected: Eight, started: Eight, completed: Eight.AddHours(1));
        Issue(detected: Eight, started: Eight, completed: Eight.AddHours(2));
        Issue(detected: Eight, started: Eight, completed: Eight.AddHours(5));
        _downtime.Add(new DowntimeInterval(Eight.AddHours(3), Eight.AddHours(4)));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        (Entry(entries, "issues.start_to_finish.p50").Value, Entry(entries, "issues.start_to_finish.p90").Value)
            .ShouldBe((7200m, 4 * 3600m));
        Entry(entries, "issues.start_to_finish.p50").Denominator.ShouldBe(3m);
    }

    [Fact]
    public void ACompletedIssueWithNoStartIsUnknownInStartToFinish()
    {
        // Arrange
        Issue(detected: Eight, started: null, completed: Eight.AddHours(1));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry p50 = Entry(entries, "issues.start_to_finish.p50");
        (p50.Value, p50.Denominator, p50.UnknownCount).ShouldBe((null, 0m, 1));
    }

    [Fact]
    public void AnIssueStartedBeforeTheFirstHostSessionIsUnknownInStartToFinish()
    {
        // Arrange
        _sessionsRecordedSince = Eight.AddMinutes(1);
        Issue(detected: Eight, started: Eight, completed: Eight.AddHours(1));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        Entry(entries, "issues.start_to_finish.p90").UnknownCount.ShouldBe(1);
    }

    [Fact]
    public void AnIssueCompletedOutsideTheWindowIsLeftOutOfStartToFinish()
    {
        // Arrange
        Issue(detected: Eight, started: Eight, completed: To);

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry p50 = Entry(entries, "issues.start_to_finish.p50");
        (p50.Denominator, p50.UnknownCount).ShouldBe((0m, 0));
    }

    [Fact]
    public void CompletedIssuesAreSplitByOutcomeWithNoDenominator()
    {
        // Arrange
        Issue(detected: Eight, started: Eight, completed: Eight.AddHours(1), merged: true);
        Issue(detected: Eight, started: Eight, completed: Eight.AddHours(2), merged: true);
        Issue(detected: Eight, started: null, completed: Eight.AddHours(3), merged: false);

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry merged = Entry(entries, "issues.completed.by_outcome.merged");
        MetricEntry closed = Entry(entries, "issues.completed.by_outcome.closed");
        (merged.Value, closed.Value, merged.Denominator, merged.NoData).ShouldBe((2m, 1m, null, false));
        merged.Direction.ShouldBe(MetricDirection.HigherIsBetter);
    }

    [Fact]
    public void WithNoIssueCompletedBothOutcomesHaveNoData()
    {
        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        (Entry(entries, "issues.completed.by_outcome.merged").NoData, Entry(entries, "issues.completed.by_outcome.closed").NoData)
            .ShouldBe((true, true));
    }

    private IReadOnlyList<MetricEntry> Run() =>
        FlowComposer.Compose(From, To, _issues, new DowntimeHistory(_sessionsRecordedSince, _downtime));

    private IssueFlowFacts Issue(
        DateTimeOffset detected,
        DateTimeOffset? started,
        DateTimeOffset? completed = null,
        bool merged = true,
        bool detectedBeforeLog = false)
    {
        IssueFlowFacts issue = new(
            IssueId.New(),
            detected,
            started,
            completed is { } at ? new IssueCompletion(at, merged) : null,
            detectedBeforeLog);
        _issues.Add(issue);
        return issue;
    }

    private static MetricEntry Entry(IReadOnlyList<MetricEntry> entries, string id) => entries.Single(e => e.Id.Value == id);
}
