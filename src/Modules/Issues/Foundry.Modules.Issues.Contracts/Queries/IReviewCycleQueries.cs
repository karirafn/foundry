using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Issues.Contracts;

/// <summary>The issues whose pull request waits in review or is on its way back to it.</summary>
public interface IReviewCycleQueries
{
    /// <summary>
    /// The numbers of the repository's issues in <c>review</c>, or in a state a revision passes through on its way
    /// back to review: <c>revision_queued</c>, <c>revision_in_progress</c>, <c>rebase_pending</c>,
    /// <c>checks_pending</c>, <c>review_queued</c> and <c>review_in_progress</c>.
    /// </summary>
    Task<IReadOnlySet<int>> GetReviewCycleIssueNumbersAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken);
}
