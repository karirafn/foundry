using System.Globalization;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Issues.Features;

internal sealed class FinishedIssueQueries(
    DbContext db,
    IRepositoryDispatchQueries repositoryDispatchQueries) : IFinishedIssueQueries
{
    public async Task<FinishedIssueDispatch?> GetFinishedIssueAsync(IssueId issueId, CancellationToken cancellationToken)
    {
        Issue? issue = await db.Set<Issue>().AsNoTracking().FirstOrDefaultAsync(i => i.Id == issueId, cancellationToken);

        if (issue is null)
        {
            return null;
        }

        RepositoryDispatchInfo? dispatchInfo = await repositoryDispatchQueries.GetDispatchInfoAsync(
            issue.MonitoredRepositoryId,
            cancellationToken);

        if (dispatchInfo is null)
        {
            return null;
        }

        List<IssueStepTransition> rows = await db.Set<IssueStepTransition>()
            .AsNoTracking()
            .Where(t => t.IssueId == issueId)
            .OrderBy(t => t.Sequence)
            .ToListAsync(cancellationToken);

        return new FinishedIssueDispatch(
            issue.Id,
            issue.IssueNumber,
            issue.Title,
            dispatchInfo.RepositorySlug,
            dispatchInfo.CloneUrl,
            issue.MonitoredRepositoryId,
            dispatchInfo.Provider,
            dispatchInfo.IssueApiUrlBase + "/" + issue.IssueNumber.ToString(CultureInfo.InvariantCulture),
            [.. rows.Select(row => new IssueTransitionFact(
                row.State,
                row.Cause,
                row.Round,
                row.WorkerRunId?.Value,
                row.Actor?.ToString().ToLowerInvariant(),
                row.EnteredAt))],
            issue.Clarifications,
            issue.DemandEscalated,
            issue.LinkedPullRequestUrl);
    }
}
