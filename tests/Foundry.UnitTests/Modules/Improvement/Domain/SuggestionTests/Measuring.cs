using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.SuggestionTests;

public sealed class Measuring
{
    private const string PullRequestUrl = "https://github.com/owner/repo/pull/8";

    private static readonly DateTimeOffset MergedAt = RaisedAt.AddDays(2);

    private static readonly CommitSha MergeCommit = CommitSha.From("ca8061f07b5114e99b114023e6bf6e0b97a5ad06");

    private static Suggestion Filed(MonitoredRepositoryId? target = null)
    {
        Suggestion suggestion = RaiseOpen(Entry("e1"), target: target);
        suggestion.MarkIssueCreated(7, "https://github.com/owner/repo/issues/7", triggerLabelApplied: true, RaisedAt.AddDays(1))
            .ShouldBeTrue();
        return suggestion;
    }

    [Fact]
    public void WhenASuggestionForAnotherRepositoryMerges_ItsAfterWindowStartsAtTheMerge()
    {
        // Arrange
        Suggestion suggestion = Filed(MonitoredRepositoryId.New());

        // Act
        bool merged = suggestion.MarkMerged(MergedAt, PullRequestUrl);

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => merged.ShouldBeTrue(),
            () => suggestion.State.ShouldBe(SuggestionState.Merged),
            () => suggestion.MergedAt.ShouldBe(MergedAt),
            () => suggestion.MergedPullRequestUrl.ShouldBe(PullRequestUrl),
            () => suggestion.AfterWindowStart.ShouldBe(MergedAt));
    }

    [Fact]
    public void WhenAFoundrySuggestionMerges_ItsAfterWindowWaitsForARunThatCarriesTheChange()
    {
        // Arrange
        Suggestion suggestion = Filed();

        // Act
        suggestion.MarkMerged(MergedAt, PullRequestUrl);

        // Assert
        (suggestion.State, suggestion.AfterWindowStart).ShouldBe((SuggestionState.Merged, null));
    }

    [Fact]
    public void WhenAFoundrySuggestionsMergeCommitIsRecorded_KeepsTheFirstOne()
    {
        // Arrange
        Suggestion suggestion = Filed();
        suggestion.MarkMerged(MergedAt, PullRequestUrl);

        // Act
        bool first = suggestion.RecordMergeCommit(MergeCommit);
        bool second = suggestion.RecordMergeCommit(CommitSha.From("f13731c44acf96f2e5d6f0080f54e09215e36248"));

        // Assert
        (first, second, suggestion.MergeCommit).ShouldBe((true, false, MergeCommit));
    }

    [Fact]
    public void WhenTheAfterWindowStartsBeforeTheMerge_ChangesNothing()
    {
        // Arrange
        Suggestion suggestion = Filed();
        suggestion.MarkMerged(MergedAt, PullRequestUrl);

        // Act
        bool started = suggestion.StartAfterWindow(MergedAt.AddMinutes(-1));

        // Assert
        (started, suggestion.AfterWindowStart).ShouldBe((false, null));
    }

    [Fact]
    public void WhenMeasured_RecordsTheWindowTheEntriesAndTheOutcome()
    {
        // Arrange
        Suggestion suggestion = Filed();
        suggestion.MarkMerged(MergedAt, PullRequestUrl);
        suggestion.StartAfterWindow(MergedAt.AddHours(1)).ShouldBeTrue();
        MeasuredEntry entry = MeasuredEntry.Compare(
            "e1",
            "definition of e1",
            new WindowFigure(30m, 100m, MetricDirection.LowerIsBetter),
            new WindowFigure(10m, 50m, MetricDirection.LowerIsBetter));

        // Act
        bool measured = suggestion.MarkMeasured(
            Measurement.Over(MergedAt.AddHours(1), MergedAt.AddDays(5), [entry]),
            MergedAt.AddDays(5));

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => measured.ShouldBeTrue(),
            () => suggestion.State.ShouldBe(SuggestionState.Measured),
            () => suggestion.Outcome.ShouldBe(MeasurementOutcome.Helped),
            () => suggestion.AfterWindowStart.ShouldBe(MergedAt.AddHours(1)),
            () => suggestion.AfterWindowEnd.ShouldBe(MergedAt.AddDays(5)),
            () => suggestion.MeasuredEntries.ShouldHaveSingleItem().EntryId.ShouldBe("e1"),
            () => suggestion.StateHistory[^1].Reason.ShouldBe("measured: helped"));
    }
}
