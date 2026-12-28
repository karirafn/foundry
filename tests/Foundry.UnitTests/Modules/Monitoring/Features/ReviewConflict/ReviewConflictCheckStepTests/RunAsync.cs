using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.ReviewConflict;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Monitoring.Features.ReviewConflict.ReviewConflictFixture;

namespace Foundry.UnitTests.Modules.Monitoring.Features.ReviewConflict.ReviewConflictCheckStepTests;

/// <summary>
/// The review conflict check end to end through its completion handler: oldest-first checks, deduplicated pairs and
/// one conflict fix per repository at a time.
/// </summary>
public sealed class RunAsync : IAsyncDisposable
{
    private readonly ReviewConflictFixture _fixture = new();

    ValueTask IAsyncDisposable.DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task WithPullRequestsInReview_RequestsACheckOfTheOldestFirstKeyedByItsPair()
    {
        // Arrange
        _fixture.InReview(1, minutesAfterEntry: 30);
        _fixture.InReview(2, minutesAfterEntry: 0);

        // Act
        await _fixture.RunStepAsync();

        // Assert
        _fixture.Rebaser.Checks.ShouldHaveSingleItem()
            .ShouldBe((_fixture.Repository.Id, 2, "feat/2-thing", $"{Head(2)}:{DefaultHead}"));
        _fixture.Provider.DefaultHeadReads.ShouldBe(1);
    }

    [Fact]
    public async Task WhenEveryPairIsAlreadyChecked_MakesNoCheckRequest()
    {
        // Arrange
        _fixture.InReview(1);
        await _fixture.RunStepAsync();
        await _fixture.CompleteAsync(1, new BranchRebaseOutcome.Clean());
        _fixture.Rebaser.Checks.Clear();

        // Act
        await _fixture.RunStepAsync();

        // Assert
        _fixture.Rebaser.Checks.ShouldBeEmpty();
        _fixture.Conflicted().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheDefaultBranchMoved_ChecksTheNewPair()
    {
        // Arrange
        _fixture.InReview(1);
        await _fixture.RunStepAsync();
        await _fixture.CompleteAsync(1, new BranchRebaseOutcome.Clean());
        _fixture.Provider.DefaultHead = Result<BranchHead>.Ok(new BranchHead.Present(MovedDefaultHead));

        // Act
        await _fixture.RunStepAsync();

        // Assert
        _fixture.Rebaser.Checks.Last().CheckKey.ShouldBe($"{Head(1)}:{MovedDefaultHead}");
    }

    [Fact]
    public async Task WhenRebaseAfterRunIsOff_ReadsNothingAndRequestsNothing()
    {
        // Arrange
        await using ReviewConflictFixture off = new(rebaseAfterRun: false);
        off.InReview(1);

        // Act
        await off.RunStepAsync();

        // Assert
        off.Provider.DefaultHeadReads.ShouldBe(0);
        off.Rebaser.Checks.ShouldBeEmpty();
        off.Conflicted().ShouldBeEmpty();
    }

    [Fact]
    public async Task WithNoPullRequestInReview_ReadsNoDefaultHead()
    {
        // Act
        await _fixture.RunStepAsync();

        // Assert
        _fixture.Provider.DefaultHeadReads.ShouldBe(0);
        _fixture.Rebaser.Checks.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheDefaultHeadCannotBeRead_RequestsNothing()
    {
        // Arrange
        _fixture.InReview(1);
        _fixture.Provider.DefaultHead = Result<BranchHead>.Fail(new Error("Provider.Unavailable", "down"));

        // Act
        await _fixture.RunStepAsync();

        // Assert
        _fixture.Rebaser.Checks.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheHolderLeavesReview_TheWaitingConflictTakesTheSlotWithoutANewCheck()
    {
        // Arrange
        _fixture.InReview(1);
        _fixture.InReview(2, minutesAfterEntry: 5);
        await _fixture.RunStepAsync();
        await _fixture.CompleteAsync(1, new BranchRebaseOutcome.Conflict());
        _fixture.InRevision(1);
        await _fixture.RunStepAsync();
        await _fixture.CompleteAsync(2, new BranchRebaseOutcome.Conflict());
        _fixture.LeftReview(1);
        int checksBefore = _fixture.Rebaser.Checks.Count;

        // Act
        await _fixture.RunStepAsync();

        // Assert
        _fixture.Rebaser.Checks.Count.ShouldBe(checksBefore);
        _fixture.Conflicted().Select(e => e.IssueNumber).ShouldBe([1, 2]);
        _fixture.Rows().ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            r => r.IssueNumber.ShouldBe(2),
            r => r.HoldsSlot.ShouldBeTrue());
        _fixture.Processor.Processed.OfType<ReviewConflictQueueChanged>().Last().IssueNumbers.ShouldBe([1, 2]);
    }

    [Fact]
    public async Task WhenAConcurrentCheckTakesTheFreeSlotFirst_TheWaitingConflictKeepsWaitingAndTheQueueStillLoads()
    {
        // Arrange
        _fixture.InReview(1);
        _fixture.InReview(2, minutesAfterEntry: 5);
        await _fixture.RunStepAsync();
        await _fixture.CompleteAsync(1, new BranchRebaseOutcome.Conflict());
        _fixture.InRevision(1);
        await _fixture.RunStepAsync();
        await _fixture.CompleteAsync(2, new BranchRebaseOutcome.Conflict());
        _fixture.LeftReview(1);
        _fixture.InReview(3, minutesAfterEntry: 10);
        _fixture.ReviewCycle.BeforeNextRead = () => _fixture.TakeSlotInAnotherScopeAsync(3);

        // Act
        await _fixture.RunStepAsync();
        await _fixture.RunStepAsync();

        // Assert
        _fixture.Rows().Select(r => (r.IssueNumber, r.HoldsSlot)).ShouldBe([(2, false), (3, true)]);
    }
}
