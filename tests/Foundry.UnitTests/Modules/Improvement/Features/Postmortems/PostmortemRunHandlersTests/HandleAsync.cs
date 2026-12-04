using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Postmortems;
using Foundry.Modules.Improvement.Features.Postmortems;
using Foundry.Modules.Workers.Contracts;
using Foundry.WebApi.Persistence;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.Postmortems.PostmortemRunHandlersTests;

public sealed class HandleAsync : PostmortemDatabase
{
    private static readonly DateTimeOffset At = FinishedAt.AddMinutes(1);
    private readonly Guid _issueId = Guid.NewGuid();
    private readonly Guid _transitionId = Guid.NewGuid();
    private readonly WorkerRunId _runId = WorkerRunId.New();

    private async Task ClaimAsync(PostmortemRunClaimed @event)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        await new PostmortemRunClaimedHandler(RecordsFor(dbContext), NullLogger<PostmortemRunClaimedHandler>.Instance).HandleAsync(@event, Ct);
    }

    private async Task StartAsync(PostmortemRunStarted @event)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        await new PostmortemRunStartedHandler(RecordsFor(dbContext), NullLogger<PostmortemRunStartedHandler>.Instance).HandleAsync(@event, Ct);
    }

    private async Task FailAsync(PostmortemRunFailed @event)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        await new PostmortemRunFailedHandler(RecordsFor(dbContext), NullLogger<PostmortemRunFailedHandler>.Instance).HandleAsync(@event, Ct);
    }

    private async Task DropAsync(PostmortemRequestDropped @event)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        await new PostmortemRequestDroppedHandler(RecordsFor(dbContext), NullLogger<PostmortemRequestDroppedHandler>.Instance).HandleAsync(@event, Ct);
    }

    private PostmortemRunClaimed Claimed() => new(_issueId, _transitionId, _runId, At);

    private PostmortemRunStarted Started() => new(_issueId, _runId, At);

    private PostmortemRunFailed Failed(string category = "timed_out") => new(_issueId, _runId, category, "The run timed out.", At);

    [Fact]
    public async Task WhenItsRunIsClaimed_MovesTheRecordToClaimedWithTheRunAndRaisesTheChange()
    {
        // Arrange
        Postmortem stored = await StoreAsync(_issueId, _transitionId);

        // Act
        await ClaimAsync(Claimed());

        // Assert
        Postmortem postmortem = await ReadAsync(stored.Id);
        postmortem.ShouldSatisfyAllConditions(
            () => postmortem.Status.ShouldBe(PostmortemStatus.Claimed),
            () => postmortem.WorkerRunId.ShouldBe(_runId.Value),
            () => Dispatcher.DispatchedEvents.ShouldHaveSingleItem()
                .ShouldBe(new PostmortemStatusChanged(_issueId, "claimed", FinishedAt)));
    }

    [Fact]
    public async Task WhenTheClaimIsRedelivered_ChangesNothing()
    {
        // Arrange
        Postmortem stored = await StoreAsync(_issueId, _transitionId);
        await ClaimAsync(Claimed());

        // Act
        await ClaimAsync(Claimed());

        // Assert
        (await ReadAsync(stored.Id)).Status.ShouldBe(PostmortemStatus.Claimed);
        Dispatcher.DispatchedEvents.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WhenTheClaimNamesAnotherTerminalEntry_ChangesNothing()
    {
        // Arrange
        Postmortem stored = await StoreAsync(_issueId, _transitionId);

        // Act
        await ClaimAsync(Claimed() with { TransitionId = Guid.NewGuid() });

        // Assert
        (await ReadAsync(stored.Id)).Status.ShouldBe(PostmortemStatus.Requested);
        Dispatcher.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenItsRunStarts_MovesTheClaimedRecordToRunning()
    {
        // Arrange
        Postmortem stored = await StoreAsync(_issueId, _transitionId, p => p.Claim(_runId.Value));

        // Act
        await StartAsync(Started());

        // Assert
        (await ReadAsync(stored.Id)).Status.ShouldBe(PostmortemStatus.Running);
        Dispatcher.DispatchedEvents.ShouldHaveSingleItem()
            .ShouldBe(new PostmortemStatusChanged(_issueId, "running", FinishedAt));
    }

    [Fact]
    public async Task WhenItsRunStartsBeforeTheClaimArrives_MovesTheIssuesOpenRecordToRunningWithTheRun()
    {
        // Arrange
        Postmortem stored = await StoreAsync(_issueId, _transitionId);

        // Act
        await StartAsync(Started());

        // Assert
        Postmortem postmortem = await ReadAsync(stored.Id);
        (postmortem.Status, postmortem.WorkerRunId).ShouldBe((PostmortemStatus.Running, _runId.Value));
    }

    [Fact]
    public async Task WhenTheClaimArrivesAfterTheStart_ChangesNothing()
    {
        // Arrange
        Postmortem stored = await StoreAsync(_issueId, _transitionId);
        await StartAsync(Started());

        // Act
        await ClaimAsync(Claimed());

        // Assert
        (await ReadAsync(stored.Id)).Status.ShouldBe(PostmortemStatus.Running);
        Dispatcher.DispatchedEvents.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WhenItsRunFails_EndsTheRecordFailedWithTheCategory()
    {
        // Arrange
        Postmortem stored = await StoreAsync(_issueId, _transitionId, p => p.Claim(_runId.Value), p => p.Start(_runId.Value));

        // Act
        await FailAsync(Failed("container_error"));

        // Assert
        Postmortem postmortem = await ReadAsync(stored.Id);
        postmortem.ShouldSatisfyAllConditions(
            () => postmortem.Status.ShouldBe(PostmortemStatus.Failed),
            () => postmortem.FailureCategory.ShouldBe("container_error"),
            () => Dispatcher.DispatchedEvents.ShouldHaveSingleItem()
                .ShouldBe(new PostmortemStatusChanged(_issueId, "failed", FinishedAt)));
    }

    [Fact]
    public async Task WhenAFailureIsRedeliveredAfterTheRecordEnded_ChangesNothing()
    {
        // Arrange
        Postmortem stored = await StoreAsync(_issueId, _transitionId, p => p.Claim(_runId.Value), p => p.Complete(_runId.Value));

        // Act
        await FailAsync(Failed());

        // Assert
        (await ReadAsync(stored.Id)).Status.ShouldBe(PostmortemStatus.Completed);
        Dispatcher.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenNoRecordNamesTheFailedRun_EndsTheIssuesOpenRecordAndKeepsItsRun()
    {
        // Arrange
        Postmortem stored = await StoreAsync(_issueId, _transitionId, p => p.Claim(_runId.Value));

        // Act
        await FailAsync(Failed() with { WorkerRunId = WorkerRunId.New() });

        // Assert
        Postmortem postmortem = await ReadAsync(stored.Id);
        (postmortem.Status, postmortem.WorkerRunId).ShouldBe((PostmortemStatus.Failed, _runId.Value));
    }

    [Fact]
    public async Task WhenTheWaitingRequestIsDropped_EndsTheRecordSkippedAsRemoved()
    {
        // Arrange
        Postmortem stored = await StoreAsync(_issueId, _transitionId);

        // Act
        await DropAsync(new PostmortemRequestDropped(_issueId, _transitionId, At));

        // Assert
        Postmortem postmortem = await ReadAsync(stored.Id);
        postmortem.ShouldSatisfyAllConditions(
            () => postmortem.Status.ShouldBe(PostmortemStatus.Skipped),
            () => postmortem.SkippedReason.ShouldBe(PostmortemSkippedReason.IssueRemoved),
            () => Dispatcher.DispatchedEvents.ShouldHaveSingleItem()
                .ShouldBe(new PostmortemStatusChanged(_issueId, "skipped", FinishedAt)));
    }

    [Fact]
    public async Task WhenTheDropIsRedelivered_ChangesNothing()
    {
        // Arrange
        await StoreAsync(_issueId, _transitionId);
        await DropAsync(new PostmortemRequestDropped(_issueId, _transitionId, At));

        // Act
        await DropAsync(new PostmortemRequestDropped(_issueId, _transitionId, At));

        // Assert
        Dispatcher.DispatchedEvents.Count.ShouldBe(1);
    }
}
