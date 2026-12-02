using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Features.Postmortems;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Testing;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.Postmortems.IssueFinishedHandlerTests;

public sealed class HandleAsync
{
    private readonly CapturingIntegrationEventDispatcher _dispatcher = new();

    private async Task RunHandlerAsync(
        IssueFinished @event,
        FinishedIssueDispatch? finished,
        IReadOnlyList<IssueRunFact> runs,
        bool selfImprovementEnabled = true)
    {
        IssueFinishedHandler sut = new(
            new NullGlobalSettingsQueries(selfImprovementEnabled),
            new StubFinishedIssueQueries(finished),
            new StubIssueRunFactQueries(runs),
            _dispatcher,
            NullLogger<IssueFinishedHandler>.Instance);

        await sut.HandleAsync(@event, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhenTheRunsShowFrictionThatNeedsJudgment_RequestsOnePostmortemForTheTerminalEntry()
    {
        // Arrange
        FinishedIssueDispatch finished = Finished();
        IssueFinished @event = new(finished.IssueId.Value, IssueFinished.FailedOutcome, Guid.NewGuid(), PullRequestMerged: false);

        // Act
        await RunHandlerAsync(@event, finished, [Run("timed_out")]);

        // Assert
        PostmortemRequested requested = _dispatcher.DispatchedEvents.ShouldHaveSingleItem().ShouldBeOfType<PostmortemRequested>();
        (requested.IssueId, requested.TransitionId).ShouldBe((@event.IssueId, @event.TransitionId));
    }

    [Fact]
    public async Task WhenSelfImprovementIsOff_RequestsNoPostmortem()
    {
        // Arrange
        FinishedIssueDispatch finished = Finished();
        IssueFinished @event = new(finished.IssueId.Value, IssueFinished.FailedOutcome, Guid.NewGuid(), PullRequestMerged: false);

        // Act
        await RunHandlerAsync(@event, finished, [Run("timed_out")], selfImprovementEnabled: false);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenEveryFailureIsOneCodeAlreadyNames_RequestsNoPostmortem()
    {
        // Arrange
        FinishedIssueDispatch finished = Finished();
        IssueFinished @event = new(finished.IssueId.Value, IssueFinished.FailedOutcome, Guid.NewGuid(), PullRequestMerged: false);

        // Act
        await RunHandlerAsync(@event, finished, [Run("publish_failed")]);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheIssueIsGone_RequestsNoPostmortem()
    {
        // Arrange
        IssueFinished @event = new(Guid.NewGuid(), IssueFinished.FailedOutcome, Guid.NewGuid(), PullRequestMerged: false);

        // Act
        await RunHandlerAsync(@event, finished: null, [Run("timed_out")]);

        // Assert
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
    }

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
