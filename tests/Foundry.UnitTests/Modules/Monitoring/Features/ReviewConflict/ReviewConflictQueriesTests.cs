using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Monitoring.Features.ReviewConflict.ReviewConflictFixture;

namespace Foundry.UnitTests.Modules.Monitoring.Features.ReviewConflict;

/// <summary>The batch read of conflict waits the board summaries carry.</summary>
public sealed class ReviewConflictQueriesTests : IAsyncDisposable
{
    private readonly ReviewConflictFixture _fixture = new();

    ValueTask IAsyncDisposable.DisposeAsync() => _fixture.DisposeAsync();

    private async Task CheckedAsync(int number, BranchRebaseOutcome outcome)
    {
        await _fixture.RunStepAsync();
        await _fixture.CompleteAsync(number, outcome);
    }

    private async Task HolderAndWaiterAsync()
    {
        _fixture.InReview(1);
        _fixture.InReview(2, minutesAfterEntry: 5);
        await CheckedAsync(1, new BranchRebaseOutcome.Conflict());
        _fixture.InRevision(1);
        await CheckedAsync(2, new BranchRebaseOutcome.Conflict());
    }

    private Task<IReadOnlyDictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int>> WaitsAsync(
        params (int IssueNumber, string? Head)[] issues) =>
        _fixture.Queries().GetConflictWaitsAsync(
            issues.Select(i => (_fixture.Repository.Id, i.IssueNumber, i.Head)).ToList(),
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task AConflictWaitingForTheHolder_IsKeyedToTheHolderAndTheHolderIsLeftOut()
    {
        // Arrange
        await HolderAndWaiterAsync();

        // Act
        IReadOnlyDictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int> waits =
            await WaitsAsync((1, Head(1)), (2, Head(2)));

        // Assert
        waits.ShouldHaveSingleItem().ShouldBe(new KeyValuePair<(MonitoredRepositoryId, int), int>((_fixture.Repository.Id, 2), 1));
    }

    [Fact]
    public async Task AWaiterWhoseHeadMovedSinceItsCheck_IsLeftOut()
    {
        // Arrange
        await HolderAndWaiterAsync();

        // Act
        IReadOnlyDictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int> waits =
            await WaitsAsync((2, Head(2, version: 2)));

        // Assert
        waits.ShouldBeEmpty();
    }

    [Fact]
    public async Task AWaiterWhoseHolderLeftTheReviewCycle_IsLeftOut()
    {
        // Arrange
        await HolderAndWaiterAsync();
        _fixture.LeftReview(1);

        // Act
        IReadOnlyDictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int> waits =
            await WaitsAsync((2, Head(2)));

        // Assert
        waits.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnIssueInARepositoryWithNoChecks_IsLeftOut()
    {
        // Arrange
        await HolderAndWaiterAsync();

        // Act
        IReadOnlyDictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int> waits =
            await _fixture.Queries().GetConflictWaitsAsync(
                [(MonitoredRepositoryId.New(), 2, Head(2))],
                TestContext.Current.CancellationToken);

        // Assert
        waits.ShouldBeEmpty();
    }
}
