using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Monitoring.Features.ReviewConflict;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Monitoring.Features.ReviewConflict.ReviewConflictFixture;

namespace Foundry.UnitTests.Modules.Monitoring.Features.ReviewConflict.ReviewConflictSlotReleaseTests;

/// <summary>An issue leaving the review cycle nudges the review conflict check only when its conflict fix holds the slot.</summary>
public sealed class HandleAsync : IAsyncDisposable
{
    private const int Holder = 1;
    private const int Waiting = 2;

    private readonly ReviewConflictFixture _fixture = new();

    ValueTask IAsyncDisposable.DisposeAsync() => _fixture.DisposeAsync();

    private async Task HolderAndWaitingAsync()
    {
        _fixture.InReview(Holder);
        _fixture.InReview(Waiting, minutesAfterEntry: 5);
        await _fixture.RunStepAsync();
        await _fixture.CompleteAsync(Holder, new BranchRebaseOutcome.Conflict());
        _fixture.InRevision(Holder);
        await _fixture.RunStepAsync();
        await _fixture.CompleteAsync(Waiting, new BranchRebaseOutcome.Conflict());
        _fixture.DrainNudges();
    }

    private ReviewConflictSlotRelease SlotRelease() => new(_fixture.DbContext, _fixture.NudgeQueue);

    private IssueId SummaryOf(int number)
    {
        IssueId id = new(Guid.NewGuid());
        _fixture.IssueQueries.Summaries[id] = new IssueSummary(
            id.Value,
            number,
            "Title",
            "completed",
            "owner/repo",
            Entered,
            $"https://github.com/owner/repo/issues/{number}",
            FailureClassification: null,
            RepositoryEligibilityStatus: null,
            RunStats: null,
            Stage: "done",
            NeedsAction: false,
            AwaitsDispatch: false,
            RepositoryId: _fixture.Repository.Id.Value,
            WaitsOnBlockers: false,
            EnteredStateAt: Now);
        return id;
    }

    private Task FinishedAsync(IssueId id) =>
        new ReviewConflictIssueFinishedHandler(_fixture.IssueQueries, SlotRelease()).HandleAsync(
            new IssueFinished(id.Value, IssueFinished.CompletedOutcome, Guid.NewGuid(), PullRequestMerged: true),
            TestContext.Current.CancellationToken);

    private NudgeKey ReviewConflictKey => new(_fixture.Repository.Id, NudgePass.ReviewConflict);

    [Fact]
    public async Task IssueFinished_OfTheSlotHolder_NudgesTheReviewConflictCheck()
    {
        // Arrange
        await HolderAndWaitingAsync();

        // Act
        await FinishedAsync(SummaryOf(Holder));

        // Assert
        _fixture.DrainNudges().ShouldHaveSingleItem().Key.ShouldBe(ReviewConflictKey);
    }

    [Fact]
    public async Task IssueFinished_OfAnIssueThatOnlyWaits_NudgesNothing()
    {
        // Arrange
        await HolderAndWaitingAsync();

        // Act
        await FinishedAsync(SummaryOf(Waiting));

        // Assert
        _fixture.DrainNudges().ShouldBeEmpty();
    }

    [Fact]
    public async Task IssueFinished_OfAnIssueTheIssuesModuleNoLongerKnows_NudgesNothing()
    {
        // Arrange
        await HolderAndWaitingAsync();

        // Act
        await FinishedAsync(new IssueId(Guid.NewGuid()));

        // Assert
        _fixture.DrainNudges().ShouldBeEmpty();
    }

    [Fact]
    public async Task IssueEnteredMergePending_OfTheSlotHolder_NudgesTheReviewConflictCheck()
    {
        // Arrange
        await HolderAndWaitingAsync();

        // Act
        await new ReviewConflictIssueEnteredMergePendingHandler(SlotRelease()).HandleAsync(
            new IssueEnteredMergePending(_fixture.Repository.Id, Holder, Now),
            TestContext.Current.CancellationToken);

        // Assert
        _fixture.DrainNudges().ShouldHaveSingleItem().Key.ShouldBe(ReviewConflictKey);
    }

    [Fact]
    public async Task IssueEnteredAwaitingInput_OfTheSlotHolder_NudgesTheReviewConflictCheck()
    {
        // Arrange
        await HolderAndWaitingAsync();

        // Act
        await new ReviewConflictIssueEnteredAwaitingInputHandler(SlotRelease()).HandleAsync(
            new IssueEnteredAwaitingInput(_fixture.Repository.Id, Holder),
            TestContext.Current.CancellationToken);

        // Assert
        _fixture.DrainNudges().ShouldHaveSingleItem().Key.ShouldBe(ReviewConflictKey);
    }

    [Fact]
    public async Task IssueEnteredAwaitingInput_OfAnIssueThatOnlyWaits_NudgesNothing()
    {
        // Arrange
        await HolderAndWaitingAsync();

        // Act
        await new ReviewConflictIssueEnteredAwaitingInputHandler(SlotRelease()).HandleAsync(
            new IssueEnteredAwaitingInput(_fixture.Repository.Id, Waiting),
            TestContext.Current.CancellationToken);

        // Assert
        _fixture.DrainNudges().ShouldBeEmpty();
    }
}
