using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.ReviewConflict;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Monitoring.Features.ReviewConflict.ReviewConflictFixture;

namespace Foundry.UnitTests.Modules.Monitoring.Features.ReviewConflict;

/// <summary>How a conflict check's result is recorded, and when it sends the issue to its conflict fix.</summary>
public sealed class ReviewConflictCheckCompletedHandlerTests : IAsyncDisposable
{
    private readonly ReviewConflictFixture _fixture = new();

    ValueTask IAsyncDisposable.DisposeAsync() => _fixture.DisposeAsync();

    private async Task CheckedAsync(int number, BranchRebaseOutcome outcome)
    {
        await _fixture.RunStepAsync();
        await _fixture.CompleteAsync(number, outcome);
    }

    public static TheoryData<BranchRebaseOutcome, ReviewConflictOutcome> NoConflict => new()
    {
        { new BranchRebaseOutcome.Clean(), ReviewConflictOutcome.Clean },
        { new BranchRebaseOutcome.UpToDate(), ReviewConflictOutcome.UpToDate },
    };

    [Theory]
    [MemberData(nameof(NoConflict))]
    public async Task ACleanOrUpToDateResult_RecordsThePairAndNudgesTheNextCheck(
        BranchRebaseOutcome outcome,
        ReviewConflictOutcome recorded)
    {
        // Arrange
        _fixture.InReview(1);

        // Act
        await CheckedAsync(1, outcome);

        // Assert
        _fixture.Rows().ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            r => r.Outcome.ShouldBe(recorded),
            r => r.CheckedPullRequestHeadSha.ShouldBe(Head(1)),
            r => r.CheckedDefaultHeadSha.ShouldBe(DefaultHead),
            r => r.HoldsSlot.ShouldBeFalse(),
            r => r.CheckedAt.ShouldBe(Now));
        _fixture.Conflicted().ShouldBeEmpty();
        _fixture.DrainNudges().ShouldHaveSingleItem().Key
            .ShouldBe(new NudgeKey(_fixture.Repository.Id, NudgePass.ReviewConflict));
    }

    [Fact]
    public async Task AConflictWithTheSlotFree_TakesTheSlotAndRaisesReviewPullRequestConflictedWithoutANudge()
    {
        // Arrange
        _fixture.InReview(1);

        // Act
        await CheckedAsync(1, new BranchRebaseOutcome.Conflict());

        // Assert
        _fixture.Conflicted().ShouldHaveSingleItem()
            .ShouldBe(new ReviewPullRequestConflicted(_fixture.Repository.Id, 1, Head(1)));
        _fixture.Rows().ShouldHaveSingleItem().HoldsSlot.ShouldBeTrue();
        _fixture.DrainNudges().ShouldBeEmpty();
        _fixture.Processor.Processed.OfType<ReviewConflictQueueChanged>().ShouldHaveSingleItem().IssueNumbers.ShouldBe([1]);
    }

    [Fact]
    public async Task AConflictWhileAnotherHoldsTheSlot_WaitsAndReportsTheHolder()
    {
        // Arrange
        _fixture.InReview(1);
        _fixture.InReview(2, minutesAfterEntry: 5);
        await CheckedAsync(1, new BranchRebaseOutcome.Conflict());
        _fixture.InRevision(1);

        // Act
        await CheckedAsync(2, new BranchRebaseOutcome.Conflict());

        // Assert
        _fixture.Conflicted().Select(e => e.IssueNumber).ShouldBe([1]);
        int? waitsFor = await _fixture.Queries().GetConflictWaitsForAsync(
            _fixture.Repository.Id,
            2,
            Head(2),
            TestContext.Current.CancellationToken);
        waitsFor.ShouldBe(1);
    }

    [Fact]
    public async Task ConflictWaitsFor_WhenTheHolderLeftTheReviewCycle_IsNull()
    {
        // Arrange
        _fixture.InReview(1);
        _fixture.InReview(2, minutesAfterEntry: 5);
        await CheckedAsync(1, new BranchRebaseOutcome.Conflict());
        _fixture.InRevision(1);
        await CheckedAsync(2, new BranchRebaseOutcome.Conflict());
        _fixture.LeftReview(1);

        // Act
        int? waitsFor = await _fixture.Queries().GetConflictWaitsForAsync(
            _fixture.Repository.Id,
            2,
            Head(2),
            TestContext.Current.CancellationToken);

        // Assert
        waitsFor.ShouldBeNull();
    }

    [Fact]
    public async Task AConflictAtTheAttemptCap_DoesNotTakeTheFreeSlot()
    {
        // Arrange
        _fixture.InReview(1, conflictAttempts: 2);

        // Act
        await CheckedAsync(1, new BranchRebaseOutcome.Conflict());

        // Assert
        _fixture.Conflicted().ShouldBeEmpty();
        _fixture.Rows().ShouldHaveSingleItem().HoldsSlot.ShouldBeFalse();
    }

    public static TheoryData<BranchRebaseOutcome> Unjudged => new()
    {
        new BranchRebaseOutcome.Transient("docker unavailable"),
        new BranchRebaseOutcome.NotFound(),
        new BranchRebaseOutcome.PermissionDenied(),
    };

    [Theory]
    [MemberData(nameof(Unjudged))]
    public async Task AResultThatJudgesNothing_LeavesTheRowUnchangedAndRaisesNothing(BranchRebaseOutcome outcome)
    {
        // Arrange
        _fixture.InReview(1);

        // Act
        await CheckedAsync(1, outcome);

        // Assert
        _fixture.Rows().ShouldBeEmpty();
        _fixture.Conflicted().ShouldBeEmpty();
        _fixture.DrainNudges().ShouldBeEmpty();
    }

    [Fact]
    public async Task AResultForAHeadThePullRequestNoLongerHas_IsIgnored()
    {
        // Arrange
        _fixture.InReview(1);
        await _fixture.RunStepAsync();
        _fixture.InReview(1, verifiedHead: Head(1, version: 2));

        // Act
        await _fixture.CompleteAsync(1, new BranchRebaseOutcome.Conflict());

        // Assert
        _fixture.Rows().ShouldBeEmpty();
        _fixture.Conflicted().ShouldBeEmpty();
    }

    [Fact]
    public async Task ACompletionWithoutACheckKey_IsLeftToTheRebaseStep()
    {
        // Arrange
        _fixture.InReview(1);

        // Act
        await _fixture.Handler().HandleAsync(
            new Foundry.Modules.Workers.Contracts.Events.BranchRebaseCompleted(
                _fixture.Repository.Id,
                1,
                Now,
                new BranchRebaseOutcome.Conflict()),
            TestContext.Current.CancellationToken);

        // Assert
        _fixture.Rows().ShouldBeEmpty();
        _fixture.Conflicted().ShouldBeEmpty();
    }

    [Fact]
    public async Task AConflictWhoseSlotAnotherCheckTookSinceTheLoad_WaitsForThatHolder()
    {
        // Arrange
        _fixture.InReview(1);
        _fixture.InReview(2, minutesAfterEntry: 5);
        _fixture.ReviewCycle.BeforeNextRead = () => _fixture.TakeSlotInAnotherScopeAsync(1);

        // Act
        await _fixture.CompleteAsync(2, new BranchRebaseOutcome.Conflict(), checkKey: $"{Head(2)}:{DefaultHead}");

        // Assert
        List<ReviewConflictCheck> rows = _fixture.Rows();
        rows.Select(r => (r.IssueNumber, r.HoldsSlot)).ShouldBe([(1, true), (2, false)]);
        (await _fixture.Queries().GetConflictWaitsForAsync(_fixture.Repository.Id, 2, Head(2), TestContext.Current.CancellationToken))
            .ShouldBe(1);
    }
}
