using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Issues.Features.Timeline;

/// <summary>Reads what an issue's Timeline is composed from and composes it.</summary>
internal sealed class IssueTimelineQueries(
    DbContext db,
    IssueStepTransitionQueries transitionQueries,
    IWorkerRunQueries workerRunQueries,
    IWorkerMetricsQueries workerMetricsQueries)
{
    public async Task<Result<IssueTimeline>> GetIssueTimelineAsync(IssueId issueId, CancellationToken cancellationToken)
    {
        Issue? issue = await db.Set<Issue>()
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == issueId, cancellationToken);

        if (issue is null)
        {
            return Result<IssueTimeline>.Fail(IssueErrors.NotFound(issueId));
        }

        List<TimelineTransition> log = [.. (await transitionQueries.GetForIssueAsync(issueId, cancellationToken))
            .Select(TimelineTransition.From)];
        IReadOnlyList<IssueRunSummary> runs = await workerRunQueries.GetRunsForIssueAsync(issueId.Value, cancellationToken);
        DowntimeHistory? downtime = IssueTimelineComposer.DowntimeWindow(log) is { } window
            ? await workerMetricsQueries.GetDowntimeIntervalsAsync(window.From, window.To, cancellationToken)
            : null;

        return IssueTimelineComposer.Compose(
            log,
            runs,
            issue.Clarifications,
            part => ClarificationMapping.BuildInputPartDetails(issue.Url, part),
            FocusRunId(issue),
            downtime);
    }

    // The run the issue detail's state details point at; in review that is the review run rather than the implement run.
    private static Guid? FocusRunId(Issue issue)
    {
        Guid? stateRunId = IssueStateDetailsMapping.BuildStateDetails(issue, transientRetry: null)?.WorkerRunId;
        return issue is ReviewIssue && issue.LatestReview is { } latestReview ? latestReview.RunId.Value : stateRunId;
    }
}
