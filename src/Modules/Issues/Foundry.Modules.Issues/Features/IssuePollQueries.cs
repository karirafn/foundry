using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.StateChanges;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;

using Microsoft.EntityFrameworkCore;

using static Foundry.Modules.Issues.Features.IssueQueries;

namespace Foundry.Modules.Issues.Features;

internal sealed class IssuePollQueries(
    DbContext db,
    IGlobalSettingsQueries globalSettingsQueries) : IIssuePollQueries
{
    public async Task<IReadOnlySet<int>> GetKnownIssueNumbersAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        List<int> numbers = await db.Set<Issue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Select(i => i.IssueNumber)
            .ToListAsync(cancellationToken);

        return numbers.ToHashSet();
    }

    public async Task<IReadOnlyDictionary<int, IssueSnapshot>> GetIssueSnapshotsAsync(
        MonitoredRepositoryId repositoryId,
        IReadOnlySet<int> issueNumbers,
        CancellationToken cancellationToken)
    {
        List<int> numberList = issueNumbers.ToList();

        Dictionary<int, IssueSnapshot> snapshots = await db.Set<Issue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Where(i => numberList.Contains(i.IssueNumber))
            .Select(i => new { i.IssueNumber, Snapshot = new IssueSnapshot(i.Title, i.Labels) })
            .ToDictionaryAsync(x => x.IssueNumber, x => x.Snapshot, cancellationToken);

        return snapshots;
    }

    public async Task<IReadOnlySet<int>> GetDispatchCandidateIssueNumbersAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        // EF Core cannot translate a C# instance method call into SQL, so the type-pattern
        // Where clause is kept explicit here. Only the concrete states that ProcessIssueDependenciesHandler
        // acts on are included: the queued and blocked pairs for fresh work, triage, revisions and continuations, so
        // an issue with open blockers starts no run and its closing blockers release it (ADR 0102), and the other
        // triage states so their blockers are current when a ready verdict sends the issue through the dependency
        // check (ADR 0097). Concrete queued types are named (never the QueuedIssue base type) because a queued review
        // also derives from QueuedIssue and is not gated.
        List<int> numbers = await db.Set<Issue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Where(i =>
                i is DetectedIssue ||
                i is TriageQueuedIssue ||
                i is TriageInProgressIssue ||
                i is TriageFailedIssue ||
                i is FreshQueuedIssue ||
                i is BlockedIssue ||
                i is TriageBlockedIssue ||
                i is RevisionQueuedIssue ||
                i is RevisionBlockedIssue ||
                i is ContinuationQueuedIssue ||
                i is ContinuationBlockedIssue)
            .Select(i => i.IssueNumber)
            .ToListAsync(cancellationToken);

        return numbers.ToHashSet();
    }

    public async Task<IReadOnlySet<int>> GetUntrackableIssueNumbersAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        List<int> numbers = await db.Set<Issue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Where(BuildTypeOrPredicate(IssueStateRegistry.Resting))
            .Select(i => i.IssueNumber)
            .ToListAsync(cancellationToken);

        return numbers.ToHashSet();
    }

    public async Task<IReadOnlySet<int>> GetUnpublishedRunIssueNumbersAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        List<int> numbers = await db.Set<Issue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Where(i => i is PublishBlockedIssue || i is PublishFailedIssue)
            .Select(i => i.IssueNumber)
            .ToListAsync(cancellationToken);

        return numbers.ToHashSet();
    }

    public async Task<IReadOnlyList<MarkReadyPendingIssueInfo>> GetMarkReadyPendingIssuesAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        return await db.Set<MarkReadyPendingIssue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Select(i => new MarkReadyPendingIssueInfo(
                i.IssueNumber,
                i.PullRequestUrl,
                i.EnteredStateAt,
                i.IsPullRequestMarkedReady))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ReviewIssueInfo>> GetReviewIssuesAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        // ChecksOutcome is a JSON value conversion, so EF evaluates the Passed test client-side in this final projection.
        return await db.Set<ReviewIssue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Select(i => new ReviewIssueInfo(
                i.IssueNumber,
                i.PullRequestUrl,
                i.FeedbackCutoffAt,
                i.VerifiedHeadSha,
                i.ChecksOutcome is ChecksOutcome.Passed,
                i.IsPullRequestMarkedReady,
                i.BranchName,
                i.EnteredStateAt,
                i.RebaseConflictAttempts,
                RebasePendingIssue.MaxRebaseConflictAttempts))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ReviewStepIssueInfo>> GetReviewStepIssuesAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        // Each review-step state maps pull_request_url on its own type, so the three are read separately.
        List<ReviewStepIssueInfo> queued = await db.Set<ReviewQueuedIssue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Select(i => new ReviewStepIssueInfo(i.IssueNumber, i.PullRequestUrl))
            .ToListAsync(cancellationToken);

        List<ReviewStepIssueInfo> inProgress = await db.Set<ReviewInProgressIssue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Select(i => new ReviewStepIssueInfo(i.IssueNumber, i.PullRequestUrl))
            .ToListAsync(cancellationToken);

        List<ReviewStepIssueInfo> failed = await db.Set<ReviewFailedIssue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Select(i => new ReviewStepIssueInfo(i.IssueNumber, i.PullRequestUrl))
            .ToListAsync(cancellationToken);

        return [.. queued, .. inProgress, .. failed];
    }

    public async Task<IReadOnlyList<QueuedRevisionIssueInfo>> GetQueuedRevisionIssuesAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        // Each state maps pull_request_url on its own type, so the two are read separately.
        List<QueuedRevisionIssueInfo> queued = await db.Set<RevisionQueuedIssue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Select(i => new QueuedRevisionIssueInfo(i.IssueNumber, i.PullRequestUrl))
            .ToListAsync(cancellationToken);

        List<QueuedRevisionIssueInfo> blocked = await db.Set<RevisionBlockedIssue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Select(i => new QueuedRevisionIssueInfo(i.IssueNumber, i.PullRequestUrl))
            .ToListAsync(cancellationToken);

        return [.. queued, .. blocked];
    }

    public async Task<IReadOnlyList<ChecksPendingIssueInfo>> GetChecksPendingIssuesAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        return await db.Set<ChecksPendingIssue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Select(i => new ChecksPendingIssueInfo(
                i.IssueNumber,
                i.PullRequestUrl,
                i.EnteredChecksPendingAt,
                i.FeedbackCutoffAt,
                i.BranchName,
                i.OwedChecksRetryHeadSha,
                i.ChecksRetriedAt,
                i.InfrastructureChecksRetryHeadSha,
                i.FixChecksRetryHeadSha,
                i.ChecksFixAttempts >= ChecksPendingIssue.ChecksMaxFixPushes))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<RebasePendingIssueInfo>> GetRebasePendingIssuesAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        // The reason is a JSON column, so the check-only flag is read in memory over the repository's few rebases.
        List<RebasePendingIssue> issues = await db.Set<RebasePendingIssue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .ToListAsync(cancellationToken);

        return
        [
            .. issues.Select(i => new RebasePendingIssueInfo(
                i.IssueNumber,
                i.PullRequestUrl,
                i.EnteredRebasePendingAt,
                i.Reason is RebasePendingReason.BeforeReady { CheckOnly: true },
                i.BranchName)),
        ];
    }

    public async Task<IReadOnlyList<MergePendingIssueInfo>> GetMergePendingIssuesAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        return await db.Set<MergePendingIssue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Select(i => new MergePendingIssueInfo(
                i.IssueNumber,
                i.PullRequestUrl,
                i.BranchName,
                i.HeadSha,
                i.FeedbackCutoffAt,
                i.EnteredMergePendingAt,
                i.IsPullRequestMarkedReady))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<MergeQueueIssueInfo>> GetMergeQueueIssuesAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        // The reasons are JSON columns, so the catch-up test runs in memory over the repository's few gate issues.
        List<ChecksPendingIssue> checksPending = await db.Set<ChecksPendingIssue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .ToListAsync(cancellationToken);
        List<RebasePendingIssue> rebasePending = await db.Set<RebasePendingIssue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .ToListAsync(cancellationToken);
        List<MergeQueueIssueInfo> mergePending = await db.Set<MergePendingIssue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .Select(i => new MergeQueueIssueInfo(i.IssueNumber, i.BranchName, false, i.HasPersonFeedback))
            .ToListAsync(cancellationToken);

        return
        [
            .. checksPending.Select(i => new MergeQueueIssueInfo(
                i.IssueNumber,
                i.BranchName,
                i.Reason is ChecksPendingReason.CatchUp,
                i.HasPersonFeedback)),
            .. rebasePending
                .Where(i => i.Reason is RebasePendingReason.CatchUp)
                .Select(i => new MergeQueueIssueInfo(i.IssueNumber, i.BranchName, true, i.HasPersonFeedback)),
            .. mergePending,
        ];
    }

    public async Task<IReadOnlyList<AwaitingInputIssueInfo>> GetAwaitingInputIssuesAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        // The resume target and post status are JSON columns, so the projection runs in memory.
        List<AwaitingInputIssue> issues = await db.Set<AwaitingInputIssue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .ToListAsync(cancellationToken);

        if (issues.Count == 0)
        {
            return [];
        }

        TimeSpan reminderDelay = await globalSettingsQueries.GetAwaitingInputReminderDelayAsync(cancellationToken);

        return issues
            .Select(i => new AwaitingInputIssueInfo(
                i.Id,
                i.IssueNumber,
                i.Url.Value.ToString(),
                i.LinkedPullRequestUrl,
                i.ResumeBranchName,
                i.Questions,
                i.Decisions,
                i.QuestionPost is QuestionPost.Posted posted
                    ? new AwaitingInputPostState.Posted(
                        posted.PostedAt,
                        posted.CommentUrl,
                        i.Reminder.DueAt(posted.PostedAt, reminderDelay))
                    : new AwaitingInputPostState.Unposted(i.QuestionPost.DueAt)))
            .ToList();
    }

    public async Task<IReadOnlyList<DependencyEdge>> GetDependencyGraphAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        List<Issue> allIssues = await db.Set<Issue>()
            .AsNoTracking()
            .Where(i => i.MonitoredRepositoryId == repositoryId)
            .ToListAsync(cancellationToken);

        List<DependencyEdge> edges = [];
        foreach (Issue issue in allIssues.Where(i => i.BlockedBy.Count > 0))
        {
            foreach (int blockerNumber in issue.BlockedBy)
            {
                edges.Add(new DependencyEdge(issue.IssueNumber, blockerNumber));
            }
        }

        return edges;
    }
}
