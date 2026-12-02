using Foundry.Modules.Improvement.Features.Measurements;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Filing;

/// <summary>
/// A filed issue that completed with its pull request merged moves its suggestion to merged; one that completed without
/// a merge was closed by a person, so its suggestion moves to closed-unmerged. A failed issue changes nothing: its
/// provider issue is still open.
/// </summary>
[IntegrationEventHandlerIdentity("Improvement.FiledIssueFinished")]
internal sealed class FiledIssueFinishedHandler(
    DbContext dbContext,
    IFinishedIssueQueries finishedIssueQueries,
    ICommitAncestryQueries commitAncestryQueries,
    TimeProvider timeProvider) : IIntegrationEventHandler<IssueFinished>
{
    public async Task HandleAsync(IssueFinished @event, CancellationToken cancellationToken)
    {
        if (@event.Outcome != IssueFinished.CompletedOutcome)
        {
            return;
        }

        if (await finishedIssueQueries.GetFinishedIssueAsync(IssueId.From(@event.IssueId), cancellationToken) is not { } issue)
        {
            return;
        }

        if (@event.PullRequestMerged)
        {
            await FiledIssueClosure.MarkMergedAsync(
                dbContext,
                commitAncestryQueries,
                issue.MonitoredRepositoryId,
                issue.IssueNumber,
                issue.PullRequestUrl,
                timeProvider.GetUtcNow(),
                cancellationToken);
            return;
        }

        await FiledIssueClosure.CloseUnmergedAsync(
            dbContext,
            issue.MonitoredRepositoryId,
            issue.IssueNumber,
            timeProvider.GetUtcNow(),
            cancellationToken);
    }
}
