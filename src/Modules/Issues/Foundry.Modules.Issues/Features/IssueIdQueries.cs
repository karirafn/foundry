using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Monitoring.Contracts;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Issues.Features;

internal sealed class IssueIdQueries(DbContext db) : IIssueIdQueries
{
    public async Task<IssueId?> FindAsync(MonitoredRepositoryId repositoryId, int issueNumber, CancellationToken cancellationToken)
    {
        List<IssueId> ids = await db.Set<Issue>()
            .AsNoTracking()
            .Where(issue => issue.MonitoredRepositoryId == repositoryId && issue.IssueNumber == issueNumber)
            .Select(issue => issue.Id)
            .Take(1)
            .ToListAsync(cancellationToken);

        return ids.Count == 0 ? null : ids[0];
    }
}
