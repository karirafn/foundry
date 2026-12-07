using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.Entities.WorkerRunTests;

public sealed class PhaseTimes
{
    private static readonly DateTimeOffset AttemptedAt = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ExitedAt = new(2026, 12, 7, 9, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PublishedAt = new(2026, 12, 7, 9, 31, 0, TimeSpan.Zero);
    private static readonly BranchName Branch = BranchName.From("feat/44-test");
    private static readonly RunBase Base = new(CommitSha.From("1111111111111111111111111111111111111111"), null);

    [Fact]
    public void APublishedRunThatCompletes_KeepsEveryPhaseTimeAndBothDurations()
    {
        // Arrange
        PublishingRun publishing = Attempted().Activate(ContainerId.From("c-1"), Branch, MonitoredRepositoryId.New())
            .BeginPublishing(new RunExit(0, OomKilled: false, RunStopReason.Exited, ExitedAt), "log", RunVerdict.Done([]), null);
        publishing.RecordPublished(new PublishResult.NothingToPublish(), PublishedAt);

        // Act
        CompletedRun completed = publishing.Complete(0, Branch, pullRequestUrl: null);

        // Assert
        completed.ShouldSatisfyAllConditions(
            () => completed.StartAttemptedAt.ShouldBe(AttemptedAt),
            () => completed.StartedAt.ShouldBe(publishing.StartedAt),
            () => completed.ExitedAt.ShouldBe(ExitedAt),
            () => completed.PublishedAt.ShouldBe(PublishedAt),
            () => completed.PrepareMs.ShouldBe(1500),
            () => completed.DependencyScanMs.ShouldBe(2500));
    }

    [Fact]
    public void APublishingRunThatFails_KeepsThePhaseTimesItReached()
    {
        // Arrange
        PublishingRun publishing = Attempted().Activate(ContainerId.From("c-1"), Branch, MonitoredRepositoryId.New())
            .BeginPublishing(new RunExit(1, OomKilled: false, RunStopReason.Exited, ExitedAt), "log", verdict: null, null);

        // Act
        FailedRun failed = publishing.FailPublish("push rejected", transient: false, PublishedAt).DiscardOnRequest();

        // Assert
        failed.ShouldSatisfyAllConditions(
            () => failed.StartAttemptedAt.ShouldBe(AttemptedAt),
            () => failed.StartedAt.ShouldBe(publishing.StartedAt),
            () => failed.ExitedAt.ShouldBe(ExitedAt),
            () => failed.PublishedAt.ShouldBeNull(),
            () => failed.PrepareMs.ShouldBe(1500));
    }

    [Fact]
    public void ARunWithNoBranchThatCompletes_ExitsAtItsCompletionAndNeverPublishes()
    {
        // Arrange
        ActiveRun active = Attempted().Activate(ContainerId.From("c-1"), branchName: null, MonitoredRepositoryId.New());

        // Act
        CompletedRun completed = active.Complete(0, branchName: null, pullRequestUrl: null);

        // Assert
        completed.ShouldSatisfyAllConditions(
            () => completed.StartAttemptedAt.ShouldBe(AttemptedAt),
            () => completed.StartedAt.ShouldBe(active.StartedAt),
            () => completed.ExitedAt.ShouldBe(completed.CompletedAt),
            () => completed.PublishedAt.ShouldBeNull());
    }

    [Fact]
    public void ARunWithNoBranchThatFails_ExitsAtItsFailure()
    {
        // Arrange
        ActiveRun active = Attempted().Activate(ContainerId.From("c-1"), branchName: null, MonitoredRepositoryId.New());

        // Act
        FailedRun failed = active.Fail(new FailureReason.Cancelled(), branchNameOrNull: null);

        // Assert
        failed.ShouldSatisfyAllConditions(
            () => failed.StartAttemptedAt.ShouldBe(AttemptedAt),
            () => failed.StartedAt.ShouldBe(active.StartedAt),
            () => failed.ExitedAt.ShouldBe(failed.FailedAt),
            () => failed.PublishedAt.ShouldBeNull());
    }

    [Fact]
    public void ARunThatFailsBeforeItsContainerStarts_KeepsOnlyItsStartAttemptAndDurations()
    {
        // Arrange
        StartingRun starting = Attempted();

        // Act
        FailedRun failed = starting.Fail(new FailureReason.ContainerError("docker unreachable"));

        // Assert
        failed.ShouldSatisfyAllConditions(
            () => failed.StartAttemptedAt.ShouldBe(AttemptedAt),
            () => failed.PrepareMs.ShouldBe(1500),
            () => failed.DependencyScanMs.ShouldBe(2500),
            () => failed.StartedAt.ShouldBeNull(),
            () => failed.ExitedAt.ShouldBeNull(),
            () => failed.PublishedAt.ShouldBeNull());
    }

    [Fact]
    public void ARunNeverAttempted_HasNoPhaseTimes()
    {
        // Arrange
        ClaimedIssueDispatch claim = Claim();
        StartingRun starting = StartingRun.Begin(claim.IssueId, claim.WorkerRunId, claim: claim);

        // Act
        FailedRun failed = starting.Fail(new FailureReason.ContainerError("stale"));

        // Assert
        failed.ShouldSatisfyAllConditions(
            () => failed.StartAttemptedAt.ShouldBeNull(),
            () => failed.PrepareMs.ShouldBeNull(),
            () => failed.DependencyScanMs.ShouldBeNull());
    }

    [Fact]
    public void ADurationIsKeptInWholeMilliseconds()
    {
        // Arrange
        StartingRun starting = Attempted();

        // Act
        starting.RecordPrepareDuration(TimeSpan.FromMilliseconds(12.9));

        // Assert
        starting.PrepareMs.ShouldBe(12);
    }

    private static StartingRun Attempted()
    {
        ClaimedIssueDispatch claim = Claim();
        StartingRun starting = StartingRun.Begin(claim.IssueId, claim.WorkerRunId, claim: claim);
        starting.BeginStartAttempt(AttemptedAt);
        starting.RecordPrepareDuration(TimeSpan.FromMilliseconds(1500));
        starting.RecordPreparedBase(Base, claim.MonitoredRepositoryId);
        starting.RecordDependencyScanDuration(TimeSpan.FromMilliseconds(2500));
        return starting;
    }

    private static ClaimedIssueDispatch Claim() =>
        new(
            IssueId.New(),
            WorkerRunId.New(),
            44,
            "Test Issue",
            "owner/repo",
            new Uri("https://github.com/owner/repo.git"),
            Branch,
            MonitoredRepositoryId.New(),
            new WorkerProvider.GitHub(),
            new DispatchContext.Fresh("feat/44-test"),
            "https://api.github.com/repos/owner/repo/issues/44");
}
