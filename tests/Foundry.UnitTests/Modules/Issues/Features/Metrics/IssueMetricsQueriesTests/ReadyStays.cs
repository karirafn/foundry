using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

public sealed class ReadyStays : IssueMetricsQueriesFixture
{
    [Fact]
    public async Task ATriageClaimEndsATriageStay()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        TriageQueuedIssue queued = await AddAsync(NewIssue(repositoryId, T0).TriageQueued());
        await StepAsync(queued, queued.Claim(WorkerRunId.New(), T0.AddMinutes(3)));

        // Act
        IReadOnlyList<ReadyStay> stays = await StaysAsync();

        // Assert
        stays.ShouldBe([new ReadyStay(queued.Id, repositoryId, ReadyQueue.Triage, T0, T0.AddMinutes(3))]);
    }

    [Fact]
    public async Task AFreshClaimEndsAnImplementStay()
    {
        // Arrange
        FreshQueuedIssue queued = await AddAsync(NewIssue(at: T0).FreshQueued());
        await StepAsync(queued, queued.Claim(WorkerRunId.New(), T0.AddMinutes(5)));

        // Act
        IReadOnlyList<ReadyStay> stays = await StaysAsync();

        // Assert
        stays.Select(stay => (stay.Queue, stay.ClaimedAt - stay.StartedAt)).ShouldBe([(ReadyQueue.Implement, TimeSpan.FromMinutes(5))]);
    }

    [Fact]
    public async Task ARevisionClaimEndsAnImplementStay()
    {
        // Arrange
        ChecksPendingIssue checksPending = await ChecksPendingAsync(NewIssue().FreshQueued(), T0);
        RevisionQueuedIssue revisionQueued = await FixChecksAsync(checksPending, T0.AddMinutes(30));
        await RunRevisionAsync(revisionQueued, T0.AddMinutes(32));

        // Act
        IReadOnlyList<ReadyStay> stays = await StaysAsync();

        // Assert
        stays.Select(stay => (stay.Queue, stay.StartedAt, stay.ClaimedAt)).ShouldBe(
        [
            (ReadyQueue.Implement, T0, T0.AddMinutes(10)),
            (ReadyQueue.Implement, T0.AddMinutes(30), T0.AddMinutes(32)),
        ]);
    }

    [Fact]
    public async Task AReviewClaimEndsAReviewStay()
    {
        // Arrange
        ReviewQueuedIssue queued = await AddAsync(NewIssue(at: T0).ReviewQueued());
        await StepAsync(queued, queued.Claim(WorkerRunId.New(), T0.AddMinutes(1)));

        // Act
        IReadOnlyList<ReadyStay> stays = await StaysAsync();

        // Assert
        stays.Select(stay => stay.Queue).ShouldBe([ReadyQueue.Review]);
    }

    [Fact]
    public async Task ConsecutiveReadyRowsAreOneStayFromTheFirstRow()
    {
        // Arrange
        FreshQueuedIssue queued = await AddAsync(NewIssue(at: T0).FreshQueued());
        ContinuationQueuedIssue continuation = await StepAsync(queued, queued.AdoptBranch(T0.AddMinutes(2)));
        await StepAsync(continuation, continuation.Claim(WorkerRunId.New(), T0.AddMinutes(7)));

        // Act
        IReadOnlyList<ReadyStay> stays = await StaysAsync();

        // Assert
        stays.Select(stay => (stay.Queue, stay.StartedAt, stay.ClaimedAt)).ShouldBe([(ReadyQueue.Implement, T0, T0.AddMinutes(7))]);
    }

    [Fact]
    public async Task ABlockedStretchIsNotReadyTimeAndARunEndingInItIsLeftOut()
    {
        // Arrange
        FreshQueuedIssue queued = await AddAsync(NewIssue(at: T0).FreshQueued());
        BlockedIssue blocked = await StepAsync(queued, queued.Block([7], T0.AddMinutes(5)));
        FreshQueuedIssue unblocked = await StepAsync(blocked, blocked.Unblock(T0.AddMinutes(50)));
        await StepAsync(unblocked, unblocked.Claim(WorkerRunId.New(), T0.AddMinutes(55)));

        // Act
        IReadOnlyList<ReadyStay> stays = await StaysAsync();

        // Assert
        stays.Select(stay => (stay.StartedAt, stay.ClaimedAt)).ShouldBe([(T0.AddMinutes(50), T0.AddMinutes(55))]);
    }

    [Fact]
    public async Task AStayStillReadyAtTheWindowsEndIsLeftOut()
    {
        // Arrange
        await AddAsync(NewIssue(at: T0).FreshQueued());

        // Act
        IReadOnlyList<ReadyStay> stays = await StaysAsync();

        // Assert
        stays.ShouldBeEmpty();
    }

    [Fact]
    public async Task AStayClaimedAtTheWindowsEndIsLeftOut()
    {
        // Arrange
        FreshQueuedIssue queued = await AddAsync(NewIssue(at: WindowEnd.AddMinutes(-5)).FreshQueued());
        await StepAsync(queued, queued.Claim(WorkerRunId.New(), WindowEnd));

        // Act
        IReadOnlyList<ReadyStay> stays = await StaysAsync();

        // Assert
        stays.ShouldBeEmpty();
    }

    [Fact]
    public async Task AStayThatStartedBeforeTheWindowIsLeftOutEvenWhenItsLaterRowIsInside()
    {
        // Arrange
        FreshQueuedIssue queued = await AddAsync(NewIssue(at: WindowStart.AddMinutes(-5)).FreshQueued());
        ContinuationQueuedIssue continuation = await StepAsync(queued, queued.AdoptBranch(WindowStart.AddMinutes(1)));
        await StepAsync(continuation, continuation.Claim(WorkerRunId.New(), WindowStart.AddMinutes(2)));

        // Act
        IReadOnlyList<ReadyStay> stays = await StaysAsync();

        // Assert
        stays.ShouldBeEmpty();
    }

    [Fact]
    public async Task AStayStartingAfterARowBeforeTheWindowThatWasNotReadyCounts()
    {
        // Arrange
        FreshQueuedIssue queued = await AddAsync(NewIssue(at: WindowStart.AddMinutes(-10)).FreshQueued());
        BlockedIssue blocked = await StepAsync(queued, queued.Block([7], WindowStart.AddMinutes(-5)));
        FreshQueuedIssue unblocked = await StepAsync(blocked, blocked.Unblock(WindowStart));
        await StepAsync(unblocked, unblocked.Claim(WorkerRunId.New(), WindowStart.AddMinutes(4)));

        // Act
        IReadOnlyList<ReadyStay> stays = await StaysAsync();

        // Assert
        stays.Select(stay => (stay.StartedAt, stay.ClaimedAt)).ShouldBe([(WindowStart, WindowStart.AddMinutes(4))]);
    }

    [Fact]
    public async Task AWindowThatDoesNotEndAfterItStartsIsRejected()
    {
        // Act & Assert
        await Should.ThrowAsync<ArgumentException>(() => Sut.GetReadyStaysAsync(T0, T0, Ct));
    }

    private Task<IReadOnlyList<ReadyStay>> StaysAsync() => Sut.GetReadyStaysAsync(WindowStart, WindowEnd, Ct);
}
