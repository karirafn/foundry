using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Workers.Contracts.Queries;

namespace Foundry.Modules.Issues.Features.RevertedFiles;

/// <summary>
/// The files a <c>review</c> issue offers for Allow reverted files: the paths the Diff gate reverted since the last
/// person-started round that Workers still holds the identity of.
/// </summary>
internal static class RevertedFileOffers
{
    public static Task<IReadOnlyList<RevertedFileOffer>> OfAsync(
        ReviewIssue review,
        IRevertedFileRestoreQueries queries,
        CancellationToken cancellationToken) =>
        queries.GetOffersAsync(review.MonitoredRepositoryId, review.IssueNumber, review.GateRevertedPaths, cancellationToken);
}
