using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;
using Foundry.Shared;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Workers.Features.Verdicts.ReviewVerdictTests.ReviewVerdictSamples;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

/// <summary>A run's claim and container stop are the wall clock, so each window is placed around the test's run time.</summary>
public sealed class SlotSpans : WorkerMetricsQueriesFixture
{
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

    [Fact]
    public async Task ARunsSpanRunsFromItsClaimToItsContainerStop()
    {
        // Arrange
        CompletedRun run = await CompleteAsync(Active(), _now);

        // Act
        SlotSpanHistory history = await Sut.GetSlotSpansAsync(_now.AddHours(-1), _now.AddHours(1), Ct);

        // Assert
        SlotSpan span = history.Spans.ShouldHaveSingleItem();
        (span.RunId, span.CreatedAt, span.ExitedAt).ShouldBe((run.Id.Value, run.CreatedAt, run.ExitedAt!.Value));
    }

    [Fact]
    public async Task ARunAwaitingPublicationHasStoppedItsContainerAndIsReturned()
    {
        // Arrange
        StartingRun starting = Starting(context: new DispatchContext.Fresh("feat/1-test-issue"));
        PublishingRun unpublished = starting
            .Activate(ContainerId.From("container-test"), BranchName.From("feat/1-test-issue"), MonitoredRepositoryId.New())
            .BeginPublishing(new RunExit(0, OomKilled: false, RunStopReason.Exited, _now), "log", RunVerdict.Done([]), null);
        await SeedInFlightAsync(unpublished);

        // Act
        SlotSpanHistory history = await Sut.GetSlotSpansAsync(_now.AddHours(-1), _now.AddHours(1), Ct);

        // Assert
        history.Spans.ShouldHaveSingleItem().RunId.ShouldBe(unpublished.Id.Value);
    }

    [Fact]
    public async Task ASpanThatEndedBeforeTheWindowIsLeftOut()
    {
        // Arrange
        await CompleteAsync(Active(), _now);

        // Act
        SlotSpanHistory history = await Sut.GetSlotSpansAsync(_now.AddHours(1), _now.AddHours(2), Ct);

        // Assert
        history.Spans.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARunThatEndedInTheWindowWithNoContainerStopIsCountedMissing()
    {
        // Arrange
        await FailStartingAsync(Starting(), _now);

        // Act
        SlotSpanHistory history = await Sut.GetSlotSpansAsync(_now.AddHours(-1), _now.AddHours(1), Ct);

        // Assert
        (history.Spans.Count, history.MissingExitCount).ShouldBe((0, 1));
    }

    [Fact]
    public async Task ACarriedApprovalRanNoContainerAndIsNotCountedMissing()
    {
        // Arrange
        StartingRun starting = Starting(WorkerRole.Review);
        starting.RecordSuppliedReviewFacts(Facts());
        CompletedRun original = await CompleteAsync(
            starting.Activate(ContainerId.From("container-review"), branchName: null, MonitoredRepositoryId.New()),
            _now,
            reviewVerdict: Approved());
        StartingRun next = Starting(WorkerRole.Review);
        next.RecordSuppliedReviewFacts(Facts());
        await CompleteCarriedAsync(next, original.ReviewVerdict!.CarryTo("fedcba9876543210fedcba9876543210fedcba98", original.Id), _now);

        // Act
        SlotSpanHistory history = await Sut.GetSlotSpansAsync(_now.AddHours(-1), _now.AddHours(1), Ct);

        // Assert
        (history.Spans.Count, history.MissingExitCount).ShouldBe((1, 0));
    }

    [Fact]
    public async Task AWindowThatDoesNotEndAfterItStartsIsRejected()
    {
        // Act & Assert
        await Should.ThrowAsync<ArgumentException>(() => Sut.GetSlotSpansAsync(_now, _now, Ct));
    }

    private async Task FailStartingAsync(StartingRun starting, DateTimeOffset at)
    {
        FailedRun failed = starting.Fail(new FailureReason.NonZeroExit(1));
        Db.Set<WorkerRun>().Add(failed);
        await Db.SaveChangesAsync(Ct);
        Db.Entry(failed).Property(nameof(FailedRun.FailedAt)).CurrentValue = at;
        await Db.SaveChangesAsync(Ct);
        Db.ChangeTracker.Clear();
    }

    private static RecordedReviewVerdict Approved() =>
        ReviewVerdict.TryParse(Verdict([], []))
            .ShouldNotBeNull()
            .CheckAgainst(Facts(), PrincipleIds)
            .ToRecorded();
}
