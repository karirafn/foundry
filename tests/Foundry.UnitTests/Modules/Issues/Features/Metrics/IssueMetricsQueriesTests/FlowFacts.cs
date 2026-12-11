using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

public sealed class FlowFacts : IssueMetricsQueriesFixture
{
    [Fact]
    public async Task AnIssueStartedInTheWindowIsReturnedWithItsDetectionAndStart()
    {
        // Arrange
        TriageQueuedIssue queued = await AddAsync(NewIssue(at: T0).TriageQueued());
        await StepAsync(queued, queued.Claim(WorkerRunId.New(), T0.AddSeconds(4)));

        // Act
        IReadOnlyList<IssueFlowFacts> facts = await FlowFactsAsync();

        // Assert
        facts.ShouldBe([new IssueFlowFacts(queued.Id, T0, T0.AddSeconds(4), Completion: null, DetectedBeforeTransitionLog: false)]);
    }

    [Fact]
    public async Task AnIssueClaimedAgainKeepsItsFirstClaimAsItsStart()
    {
        // Arrange
        TriageQueuedIssue queued = await AddAsync(NewIssue(at: T0).TriageQueued());
        TriageInProgressIssue triaging = await StepAsync(queued, queued.Claim(WorkerRunId.New(), T0.AddSeconds(4)));
        FreshQueuedIssue ready = await StepAsync(
            triaging,
            (FreshQueuedIssue)triaging.MarkReady(new TriageVerdict.Ready(IssueKind.Feature, T0), [], T0.AddMinutes(1)));
        await StepAsync(ready, ready.Claim(WorkerRunId.New(), T0.AddMinutes(2)));

        // Act
        IReadOnlyList<IssueFlowFacts> facts = await FlowFactsAsync();

        // Assert
        facts.ShouldHaveSingleItem().StartedAt.ShouldBe(T0.AddSeconds(4));
    }

    [Fact]
    public async Task AnIssueDetectedBeforeTheLogBeganIsMarked()
    {
        // Arrange
        TriageQueuedIssue early = await AddAsync(NewIssue(at: T0).WithDetectedAt(T0.AddDays(-3)).TriageQueued());
        await StepAsync(early, early.Claim(WorkerRunId.New(), T0.AddSeconds(4)));

        // Act
        IReadOnlyList<IssueFlowFacts> facts = await FlowFactsAsync();

        // Assert
        facts.ShouldHaveSingleItem().DetectedBeforeTransitionLog.ShouldBeTrue();
    }

    [Fact]
    public async Task AnIssueCompletedInTheWindowCarriesItsCompletionAndOutcome()
    {
        // Arrange
        CompletedIssue merged = await AddAsync(NewIssue(at: WindowStart.AddDays(-2)).WithCompletedAt(T0).Merged());
        CompletedIssue closed = await AddAsync(NewIssue(at: WindowStart.AddDays(-2)).WithCompletedAt(T0.AddHours(1)).Completed());

        // Act
        IReadOnlyList<IssueFlowFacts> facts = await FlowFactsAsync();

        // Assert
        facts.Select(f => (f.IssueId, f.Completion)).ShouldBe(
            [(merged.Id, new IssueCompletion(T0, true)), (closed.Id, new IssueCompletion(T0.AddHours(1), false))],
            ignoreOrder: true);
    }

    [Fact]
    public async Task AnIssueNeitherStartedNorCompletedInTheWindowIsLeftOut()
    {
        // Arrange
        await AddAsync(NewIssue(at: T0).TriageQueued());
        await AddAsync(NewIssue(at: WindowStart.AddDays(-2)).WithCompletedAt(WindowEnd).Merged());

        // Act
        IReadOnlyList<IssueFlowFacts> facts = await FlowFactsAsync();

        // Assert
        facts.ShouldBeEmpty();
    }

    [Fact]
    public async Task AWindowThatDoesNotEndAfterItStartsIsRejected()
    {
        // Act & Assert
        await Should.ThrowAsync<ArgumentException>(() => Sut.GetFlowFactsAsync(WindowEnd, WindowStart, Ct));
    }

    private Task<IReadOnlyList<IssueFlowFacts>> FlowFactsAsync() => Sut.GetFlowFactsAsync(WindowStart, WindowEnd, Ct);
}
