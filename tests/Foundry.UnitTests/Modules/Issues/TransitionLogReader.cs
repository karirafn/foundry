using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;

using Microsoft.EntityFrameworkCore;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues;

internal static class TransitionLogReader
{
    /// <summary>The newest row of the issue's step transition log.</summary>
    public static Task<IssueStepTransition> LastAsync(DbContext db, IssueId issueId) =>
        db.Set<IssueStepTransition>()
            .Where(t => t.IssueId == issueId)
            .OrderByDescending(t => t.Sequence)
            .FirstAsync(TestContext.Current.CancellationToken);
}
