using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.ReviewConflict;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.ReviewConflict.ReviewConflictQueueTests;

public sealed class From
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static ReviewConflictCheck RowOf(MonitoredRepositoryId repositoryId, int number)
    {
        ReviewIssueInfo issue = new(
            number,
            $"https://github.com/owner/repo/pull/{number}",
            Now,
            "aaaa",
            ChecksPassed: true,
            IsPullRequestMarkedReady: true,
            BranchName: $"feat/{number}-thing",
            EnteredReviewAt: Now,
            RebaseConflictAttempts: 0,
            RebaseConflictAttemptLimit: 2);
        return ReviewConflictQueue.From(repositoryId, [])
            .Record([issue], issue, ReviewConflictPair.Of("aaaa", "bbbb"), ReviewConflictOutcome.Conflict, Now)
            .Row;
    }

    [Fact]
    public void From_ARowOfAnotherRepository_Throws()
    {
        // Arrange
        ReviewConflictCheck foreign = RowOf(MonitoredRepositoryId.New(), 1);

        // Act & Assert
        Should.Throw<ArgumentException>(() => ReviewConflictQueue.From(MonitoredRepositoryId.New(), [foreign]));
    }

    [Fact]
    public void From_TwoRowsHoldingTheSlot_Throws()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();

        // Act & Assert
        Should.Throw<ArgumentException>(() => ReviewConflictQueue.From(repositoryId, [RowOf(repositoryId, 1), RowOf(repositoryId, 2)]));
    }
}
