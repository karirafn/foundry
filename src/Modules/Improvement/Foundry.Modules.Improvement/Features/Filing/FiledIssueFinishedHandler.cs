using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Filing;

/// <summary>
/// A filed issue that completed without its pull request merging was closed by a person, so its suggestion moves to
/// closed-unmerged. A failed issue changes nothing: its provider issue is still open.
/// </summary>
[IntegrationEventHandlerIdentity("Improvement.FiledIssueFinished")]
internal sealed class FiledIssueFinishedHandler(
    DbContext dbContext,
    IFinishedIssueQueries finishedIssueQueries,
    TimeProvider timeProvider) : IIntegrationEventHandler<IssueFinished>
{
    public async Task HandleAsync(IssueFinished @event, CancellationToken cancellationToken)
    {
        if (@event.Outcome != IssueFinished.CompletedOutcome || @event.PullRequestMerged)
        {
            return;
        }

        if (await finishedIssueQueries.GetFinishedIssueAsync(IssueId.From(@event.IssueId), cancellationToken) is not { } issue)
        {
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
