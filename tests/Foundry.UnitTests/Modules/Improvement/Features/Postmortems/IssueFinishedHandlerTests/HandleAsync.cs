using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Postmortems;
using Foundry.Modules.Improvement.Features.Postmortems;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.Postmortems.IssueFinishedHandlerTests;

public sealed class HandleAsync : PostmortemDatabase
{
    private static readonly DateTimeOffset Now = FinishedAt.AddMinutes(5);

    private async Task RunHandlerAsync(
        IssueFinished @event,
        FinishedIssueDispatch? finished,
        IReadOnlyList<IssueRunFact> runs,
        bool selfImprovementEnabled = true)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        IssueFinishedHandler sut = new(
            new NullGlobalSettingsQueries(selfImprovementEnabled),
            new StubFinishedIssueQueries(finished),
            new StubIssueRunFactQueries(runs),
            RecordsFor(dbContext),
            Dispatcher,
            new FixedTimeProvider(Now),
            NullLogger<IssueFinishedHandler>.Instance);

        await sut.HandleAsync(@event, Ct);
    }

    private static IssueFinished Event(Guid issueId, DateTimeOffset? finishedAt = null) =>
        new(issueId, IssueFinished.FailedOutcome, Guid.NewGuid(), PullRequestMerged: false, finishedAt ?? FinishedAt);

    [Fact]
    public async Task WhenTheRunsShowFrictionThatNeedsJudgment_RequestsOnePostmortemForTheTerminalEntry()
    {
        // Arrange
        FinishedIssueDispatch finished = Finished();
        IssueFinished @event = Event(finished.IssueId.Value);

        // Act
        await RunHandlerAsync(@event, finished, [Run("timed_out")]);

        // Assert
        PostmortemRequested requested = Dispatcher.DispatchedEvents.OfType<PostmortemRequested>().ShouldHaveSingleItem();
        (requested.IssueId, requested.TransitionId).ShouldBe((@event.IssueId, @event.TransitionId));
    }

    [Fact]
    public async Task WhenTheRunsShowFrictionThatNeedsJudgment_RecordsTheRequestAtTheFinishTime()
    {
        // Arrange
        FinishedIssueDispatch finished = Finished();
        IssueFinished @event = Event(finished.IssueId.Value);

        // Act
        await RunHandlerAsync(@event, finished, [Run("timed_out")]);

        // Assert
        Postmortem postmortem = (await ReadAllAsync()).ShouldHaveSingleItem();
        postmortem.ShouldSatisfyAllConditions(
            () => postmortem.Status.ShouldBe(PostmortemStatus.Requested),
            () => postmortem.IssueId.ShouldBe(@event.IssueId),
            () => postmortem.TransitionId.ShouldBe(@event.TransitionId),
            () => postmortem.FinishedAt.ShouldBe(FinishedAt),
            () => Dispatcher.DispatchedEvents.OfType<PostmortemStatusChanged>().ShouldHaveSingleItem()
                .ShouldBe(new PostmortemStatusChanged(@event.IssueId, "requested", FinishedAt)));
    }

    [Fact]
    public async Task WhenSelfImprovementIsOff_RecordsItSkippedAsSwitchedOffAndRequestsNothing()
    {
        // Arrange
        FinishedIssueDispatch finished = Finished();

        // Act
        await RunHandlerAsync(Event(finished.IssueId.Value), finished, [Run("timed_out")], selfImprovementEnabled: false);

        // Assert
        AssertSkipped((await ReadAllAsync()).ShouldHaveSingleItem(), PostmortemSkippedReason.SwitchedOff);
    }

    [Fact]
    public async Task WhenEveryFailureIsOneCodeAlreadyNames_RecordsItSkippedAsNoFrictionAndRequestsNothing()
    {
        // Arrange
        FinishedIssueDispatch finished = Finished();

        // Act
        await RunHandlerAsync(Event(finished.IssueId.Value), finished, [Run("publish_failed")]);

        // Assert
        AssertSkipped((await ReadAllAsync()).ShouldHaveSingleItem(), PostmortemSkippedReason.NoFriction);
    }

    [Fact]
    public async Task WhenTheIssueIsGone_RecordsItSkippedAsRemovedAndRequestsNothing()
    {
        // Act
        await RunHandlerAsync(Event(Guid.NewGuid()), finished: null, [Run("timed_out")]);

        // Assert
        AssertSkipped((await ReadAllAsync()).ShouldHaveSingleItem(), PostmortemSkippedReason.IssueRemoved);
    }

    [Fact]
    public async Task WhenRedelivered_AddsNothing()
    {
        // Arrange
        FinishedIssueDispatch finished = Finished();
        IssueFinished @event = Event(finished.IssueId.Value);
        await RunHandlerAsync(@event, finished, [Run("timed_out")]);
        int dispatchedBefore = Dispatcher.DispatchedEvents.Count;

        // Act
        await RunHandlerAsync(@event, finished, [Run("timed_out")]);

        // Assert
        (await ReadAllAsync()).ShouldHaveSingleItem();
        Dispatcher.DispatchedEvents.Count.ShouldBe(dispatchedBefore);
    }

    [Fact]
    public async Task WhenTheEventCarriesNoFinishTime_RecordsTheTimeItWasHandled()
    {
        // Arrange
        FinishedIssueDispatch finished = Finished();
        IssueFinished @event = Event(finished.IssueId.Value) with { FinishedAt = null };

        // Act
        await RunHandlerAsync(@event, finished, [Run("publish_failed")]);

        // Assert
        (await ReadAllAsync()).ShouldHaveSingleItem().FinishedAt.ShouldBe(Now);
    }

    private void AssertSkipped(Postmortem postmortem, PostmortemSkippedReason reason) =>
        postmortem.ShouldSatisfyAllConditions(
            () => postmortem.Status.ShouldBe(PostmortemStatus.Skipped),
            () => postmortem.SkippedReason.ShouldBe(reason),
            () => Dispatcher.DispatchedEvents.OfType<PostmortemRequested>().ShouldBeEmpty(),
            () => Dispatcher.DispatchedEvents.OfType<PostmortemStatusChanged>().ShouldHaveSingleItem().Status.ShouldBe("skipped"));

    private static FinishedIssueDispatch Finished() =>
        new(
            IssueId.From(Guid.NewGuid()),
            7,
            "Title",
            "owner/repo",
            new Uri("https://example.test/owner/repo.git"),
            MonitoredRepositoryId.From(Guid.NewGuid()),
            new WorkerProvider.GitHub(),
            "https://example.test/api/issues/7",
            [new IssueTransitionFact("failed", null, 1, null, null, DateTimeOffset.UnixEpoch)],
            [],
            false);

    private static IssueRunFact Run(string failureCategory) =>
        new(
            Guid.NewGuid(),
            "implement",
            IssueRunFact.FailedOutcome,
            failureCategory,
            "done",
            [],
            0,
            0.5m,
            DateTimeOffset.UnixEpoch,
            [],
            []);

    private sealed class StubFinishedIssueQueries(FinishedIssueDispatch? finished) : IFinishedIssueQueries
    {
        public Task<FinishedIssueDispatch?> GetFinishedIssueAsync(IssueId issueId, CancellationToken cancellationToken) =>
            Task.FromResult(finished);
    }

    private sealed class StubIssueRunFactQueries(IReadOnlyList<IssueRunFact> runs) : IIssueRunFactQueries
    {
        public Task<IReadOnlyList<IssueRunFact>> GetIssueRunFactsAsync(Guid issueId, CancellationToken cancellationToken) =>
            Task.FromResult(runs);
    }
}
