using System.Linq.Expressions;

using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Issues.Features.RevertedFiles;
using Foundry.Modules.Issues.Features.StateChanges;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Issues.Features;

internal sealed class IssueQueries(
    DbContext db,
    IRepositorySlugQueries slugQueries,
    IRepositoryEligibilityQuery eligibilityQuery,
    IWorkerRunQueries workerRunQueries,
    InFlightWorkerCountQuery inFlightWorkerCountQuery,
    IGlobalSettingsQueries globalSettingsQueries,
    IMergeQueueQueries mergeQueueQueries,
    IReviewConflictQueries reviewConflictQueries,
    IRepositoryLifecycleSettingsQueries lifecycleSettingsQueries,
    IPostmortemStatusQueries postmortemStatusQueries,
    IPendingPostmortemQueries pendingPostmortemQueries,
    IRevertedFileRestoreQueries revertedFileRestoreQueries,
    IChecksRunQueries checksRunQueries,
    IChecksRunWaitQueries checksRunWaitQueries,
    TimeProvider timeProvider) : IIssueQueries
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
                i.InfrastructureChecksRetryHeadSha))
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

    public async Task<IReadOnlyList<IssueSummary>> GetIssueSummariesAsync(
        MonitoredRepositoryId? repositoryId,
        CancellationToken cancellationToken)
    {
        IQueryable<Issue> query = db.Set<Issue>()
            .AsNoTracking();

        if (repositoryId is not null)
        {
            query = query.Where(i => i.MonitoredRepositoryId == repositoryId);
        }

        List<Issue> issues = await query
            .OrderByDescending(i => i.DetectedAt)
            .ToListAsync(cancellationToken);

        return await EnrichAsync(issues, cancellationToken);
    }

    private async Task<IReadOnlyList<IssueSummary>> EnrichAsync(
        List<Issue> issues,
        CancellationToken cancellationToken)
    {
        if (issues.Count == 0)
        {
            return [];
        }

        HashSet<MonitoredRepositoryId> repositoryIds = issues
            .Select(i => i.MonitoredRepositoryId)
            .ToHashSet();

        IReadOnlyDictionary<MonitoredRepositoryId, RepositoryDisplayInfo> displayInfos = await slugQueries.GetRepositoryDisplayInfoAsync(
            repositoryIds,
            cancellationToken);

        HashSet<Guid> repositoryGuids = repositoryIds
            .Select(id => id.Value)
            .ToHashSet();

        IReadOnlyDictionary<Guid, string> eligibilityStatuses = await eligibilityQuery.GetEligibilityStatusesAsync(
            repositoryGuids,
            cancellationToken);

        List<Guid> issueIds = issues
            .Select(i => i.Id.Value)
            .ToList();

        IReadOnlyDictionary<Guid, RunAggregate> runAggregates = await workerRunQueries.GetRunAggregatesForIssuesAsync(
            issueIds,
            cancellationToken);

        IReadOnlyDictionary<Guid, WorkerRunPhase> runPhases = await GetRunPhasesAsync(issues, cancellationToken);
        IReadOnlySet<(MonitoredRepositoryId RepositoryId, int IssueNumber)> catchUpWaiting =
            await GetCatchUpWaitingAsync(issues, cancellationToken);
        IReadOnlyDictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int> conflictWaits =
            await GetConflictWaitsAsync(issues, cancellationToken);
        IReadOnlyDictionary<MonitoredRepositoryId, RepositoryLifecycleSettings> lifecycleSettings =
            await lifecycleSettingsQueries.GetLifecycleSettingsAsync(repositoryIds, cancellationToken);
        PostmortemStatuses postmortems =
            await GetPostmortemStatusesAsync(issueIds, timeProvider.GetUtcNow(), cancellationToken);
        IReadOnlySet<Guid> slotHolders =
            await workerRunQueries.GetIssueIdsWithSlotHoldingRunAsync(issueIds, cancellationToken);

        return issues
            .Select(i => ToSummary(
                i,
                displayInfos.GetValueOrDefault(i.MonitoredRepositoryId),
                eligibilityStatuses.TryGetValue(i.MonitoredRepositoryId.Value, out string? status) ? status : null,
                runAggregates,
                runPhases,
                catchUpWaiting,
                conflictWaits,
                lifecycleSettings,
                postmortems,
                slotHolders))
            .ToList();
    }

    // The post-mortems waiting for a slot in the listed eligible repositories, with their finished issues, so the
    // dashboard ranks them as DispatchCandidateSelector does. One whose issue is gone never ranks there either.
    private async Task<IReadOnlyList<WaitingPostmortemCandidate>> GetWaitingPostmortemsAsync(
        Dictionary<Guid, int> positionByRepo,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<WaitingPostmortem> waiting = await pendingPostmortemQueries.GetWaitingPostmortemsAsync(cancellationToken);

        if (waiting.Count == 0)
        {
            return [];
        }

        List<IssueId> issueIds = waiting.Select(w => IssueId.From(w.IssueId)).Distinct().ToList();
        Dictionary<IssueId, Issue> issues = await db.Set<Issue>()
            .AsNoTracking()
            .Where(i => issueIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, cancellationToken);

        return
        [
            .. waiting
                .Where(w => issues.TryGetValue(IssueId.From(w.IssueId), out Issue? issue)
                    && positionByRepo.ContainsKey(issue.MonitoredRepositoryId.Value))
                .Select(w => new WaitingPostmortemCandidate(issues[IssueId.From(w.IssueId)], w.RequestedAt)),
        ];
    }

    // The Self-improvement setting is global, so one read serves every issue in the list, and one clock reading decides
    // every issue's post-mortem decision window, the same reading that picked the completed issues for the board list.
    private async Task<PostmortemStatuses> GetPostmortemStatusesAsync(
        IReadOnlyCollection<Guid> issueIds,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        bool selfImprovementEnabled = await globalSettingsQueries.GetSelfImprovementEnabledAsync(cancellationToken);
        IReadOnlyDictionary<Guid, PostmortemStatusInfo> records =
            await postmortemStatusQueries.GetLatestPostmortemStatusesAsync(issueIds, cancellationToken);

        return new PostmortemStatuses(selfImprovementEnabled, records, now);
    }

    private sealed record PostmortemStatuses(
        bool SelfImprovementEnabled,
        IReadOnlyDictionary<Guid, PostmortemStatusInfo> Records,
        DateTimeOffset Now);

    // Only a working issue has a run that is starting or publishing, so the other issues are never asked about.
    private async Task<IReadOnlyDictionary<Guid, WorkerRunPhase>> GetRunPhasesAsync(
        IReadOnlyCollection<Issue> issues,
        CancellationToken cancellationToken)
    {
        List<Guid> workingIssueIds = issues
            .Where(IsWorking)
            .Select(i => i.Id.Value)
            .ToList();

        if (workingIssueIds.Count == 0)
        {
            return new Dictionary<Guid, WorkerRunPhase>();
        }

        return await workerRunQueries.GetRunPhasesForIssuesAsync(workingIssueIds, cancellationToken);
    }

    private static bool IsWorking(Issue issue) =>
        issue is InProgressIssue or RevisionInProgressIssue or TriageInProgressIssue or ReviewInProgressIssue;

    private static bool PublishesCommits(Issue issue) => issue is InProgressIssue or RevisionInProgressIssue;

    // Only a merge-pending issue can wait in the catch-up queue, so the queue is read only when the batch holds one.
    private async Task<IReadOnlySet<(MonitoredRepositoryId RepositoryId, int IssueNumber)>> GetCatchUpWaitingAsync(
        IReadOnlyCollection<Issue> issues,
        CancellationToken cancellationToken)
    {
        HashSet<MonitoredRepositoryId> repositoryIds = issues
            .OfType<MergePendingIssue>()
            .Select(i => i.MonitoredRepositoryId)
            .ToHashSet();

        if (repositoryIds.Count == 0)
        {
            return new HashSet<(MonitoredRepositoryId RepositoryId, int IssueNumber)>();
        }

        return await mergeQueueQueries.GetWaitingIssuesAsync(repositoryIds, cancellationToken);
    }

    // Only a review issue's conflict fix can wait for another's, so the conflict checks are read only when the batch
    // holds one.
    private async Task<IReadOnlyDictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int>> GetConflictWaitsAsync(
        IReadOnlyCollection<Issue> issues,
        CancellationToken cancellationToken)
    {
        List<(MonitoredRepositoryId RepositoryId, int IssueNumber, string? PullRequestHeadSha)> reviewIssues = issues
            .OfType<ReviewIssue>()
            .Select(i => (i.MonitoredRepositoryId, i.IssueNumber, i.VerifiedHeadSha))
            .ToList();

        if (reviewIssues.Count == 0)
        {
            return new Dictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int>();
        }

        return await reviewConflictQueries.GetConflictWaitsAsync(reviewIssues, cancellationToken);
    }

    // The board reads a non-null publish phase as "no longer running", so a starting run leaves it null.
    private static string? PublishPhaseName(
        Issue issue,
        IReadOnlyDictionary<Guid, WorkerRunPhase> runPhases)
    {
        if (!PublishesCommits(issue) || !runPhases.TryGetValue(issue.Id.Value, out WorkerRunPhase phase))
        {
            return null;
        }

        return phase switch
        {
            WorkerRunPhase.Publishing => IssueSummary.PublishingPhase,
            WorkerRunPhase.Retrying => IssueSummary.RetryingPhase,
            WorkerRunPhase.Held => IssueSummary.HeldPhase,
            _ => null,
        };
    }

    private static RunStats MapRunStats(RunAggregate aggregate) =>
        new(
            RunCount: aggregate.RunCount,
            DurationMs: aggregate.DurationMs,
            NumTurns: aggregate.NumTurns,
            TotalCostUsd: aggregate.TotalCostUsd,
            InputTokens: aggregate.InputTokens,
            OutputTokens: aggregate.OutputTokens);

    public async Task<IssueSummary?> GetIssueSummaryAsync(
        IssueId issueId,
        CancellationToken cancellationToken)
    {
        Issue? issue = await db.Set<Issue>()
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == issueId, cancellationToken);

        if (issue is null)
        {
            return null;
        }

        return await BuildSummaryAsync(issue, cancellationToken);
    }

    private async Task<IssueSummary> BuildSummaryAsync(Issue issue, CancellationToken cancellationToken)
    {
        HashSet<MonitoredRepositoryId> repoIds = [issue.MonitoredRepositoryId];
        IReadOnlyDictionary<MonitoredRepositoryId, RepositoryDisplayInfo> displayInfos = await slugQueries.GetRepositoryDisplayInfoAsync(
            repoIds,
            cancellationToken);

        HashSet<Guid> repoGuids = [issue.MonitoredRepositoryId.Value];
        IReadOnlyDictionary<Guid, string> eligibilityStatuses = await eligibilityQuery.GetEligibilityStatusesAsync(
            repoGuids,
            cancellationToken);

        string? eligibilityStatus = eligibilityStatuses.TryGetValue(issue.MonitoredRepositoryId.Value, out string? repoStatus)
            ? repoStatus
            : null;

        IReadOnlyDictionary<Guid, RunAggregate> runAggregates = await workerRunQueries.GetRunAggregatesForIssuesAsync(
            [issue.Id.Value],
            cancellationToken);

        IReadOnlyDictionary<Guid, WorkerRunPhase> runPhases = await GetRunPhasesAsync([issue], cancellationToken);
        IReadOnlySet<(MonitoredRepositoryId RepositoryId, int IssueNumber)> catchUpWaiting =
            await GetCatchUpWaitingAsync([issue], cancellationToken);
        IReadOnlyDictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int> conflictWaits =
            await GetConflictWaitsAsync([issue], cancellationToken);
        IReadOnlyDictionary<MonitoredRepositoryId, RepositoryLifecycleSettings> lifecycleSettings =
            await lifecycleSettingsQueries.GetLifecycleSettingsAsync(repoIds, cancellationToken);
        PostmortemStatuses postmortems =
            await GetPostmortemStatusesAsync([issue.Id.Value], timeProvider.GetUtcNow(), cancellationToken);
        IReadOnlySet<Guid> slotHolders =
            await workerRunQueries.GetIssueIdsWithSlotHoldingRunAsync([issue.Id.Value], cancellationToken);

        return ToSummary(
            issue,
            displayInfos.GetValueOrDefault(issue.MonitoredRepositoryId),
            eligibilityStatus,
            runAggregates,
            runPhases,
            catchUpWaiting,
            conflictWaits,
            lifecycleSettings,
            postmortems,
            slotHolders);
    }

    private static IssueSummary ToSummary(
        Issue issue,
        RepositoryDisplayInfo? displayInfo,
        string? eligibilityStatus,
        IReadOnlyDictionary<Guid, RunAggregate> runAggregates,
        IReadOnlyDictionary<Guid, WorkerRunPhase> runPhases,
        IReadOnlySet<(MonitoredRepositoryId RepositoryId, int IssueNumber)> catchUpWaiting,
        IReadOnlyDictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int> conflictWaits,
        IReadOnlyDictionary<MonitoredRepositoryId, RepositoryLifecycleSettings> lifecycleSettings,
        PostmortemStatuses postmortems,
        IReadOnlySet<Guid> slotHolders)
    {
        RebaseOutcome? rebaseOutcome = GetRebaseOutcome(issue);
        MergeOutcome? mergeOutcome = GetMergeOutcome(issue);
        ReviewOutcome? reviewOutcome = (issue as ReviewIssue)?.ReviewOutcome;
        string? publishPhase = PublishPhaseName(issue, runPhases);
        bool waitsToCatchUp = catchUpWaiting.Contains((issue.MonitoredRepositoryId, issue.IssueNumber));
        PostmortemStatusInfo? latestPostmortem = postmortems.Records.GetValueOrDefault(issue.Id.Value);
        PostmortemStatusInfo? postmortem = IssueLifecyclePath.CurrentPostmortem(issue, latestPostmortem);
        IReadOnlyList<LifecyclePathStep> lifecycle = IssueLifecyclePath.For(
            issue,
            runPhases.TryGetValue(issue.Id.Value, out WorkerRunPhase runPhase) ? runPhase : null,
            waitsToCatchUp,
            lifecycleSettings.GetValueOrDefault(issue.MonitoredRepositoryId) ?? RepositoryLifecycleSettings.Default,
            postmortems.SelfImprovementEnabled,
            postmortem);

        return new IssueSummary(
            Id: issue.Id.Value,
            IssueNumber: issue.IssueNumber,
            Title: issue.Title,
            State: GetStateDiscriminator(issue),
            RepositorySlug: displayInfo?.Slug ?? string.Empty,
            DetectedAt: issue.DetectedAt,
            Url: issue.Url.Value.ToString(),
            FailureClassification: GetFailureCategory(issue),
            RepositoryEligibilityStatus: eligibilityStatus,
            RunStats: runAggregates.TryGetValue(issue.Id.Value, out RunAggregate? aggregate)
                ? MapRunStats(aggregate)
                : null,
            Stage: StageName(issue.Stage),
            NeedsAction: issue.NeedsAction,
            AwaitsDispatch: issue.AwaitsDispatch,
            RepositoryId: issue.MonitoredRepositoryId.Value,
            WaitsOnBlockers: issue.WaitsOnBlockers,
            EnteredStateAt: issue.EnteredStateAt,
            ChecksOutcome: GetChecksOutcomeDiscriminator(issue),
            PullRequestUrl: issue.LinkedPullRequestUrl,
            RebaseOutcome: rebaseOutcome?.Discriminator,
            RebaseSkippedReason: (rebaseOutcome as RebaseOutcome.Skipped)?.Reason,
            MergeOutcome: mergeOutcome?.Discriminator,
            MergeSkippedReason: (mergeOutcome as MergeOutcome.Skipped)?.Reason,
            ProviderType: displayInfo?.ProviderType,
            RevisionTriggerKind: GetRevisionTriggerKind(issue),
            PublishPhase: publishPhase,
            RunKind: RunKindName(issue.RunKind),
            ReviewOutcome: reviewOutcome?.Discriminator,
            ReviewSkippedReason: (reviewOutcome as ReviewOutcome.Skipped)?.Reason,
            Round: issue.Round,
            Lifecycle: lifecycle.Select(ToStepInfo).ToList(),
            QuestionPostStatus: QuestionPostStatusName(issue),
            QuestionCommentUrl: ((issue as AwaitingInputIssue)?.QuestionPost as QuestionPost.Posted)?.CommentUrl,
            PostmortemSkippedReason: postmortem?.SkippedReason,
            PostmortemFailureCategory: postmortem?.FailureCategory,
            StartedAt: issue.StartedAt,
            HoldsSlot: slotHolders.Contains(issue.Id.Value),
            PullRequestMerged: (issue as CompletedIssue)?.PullRequestMerged,
            BlockedBy: BlockersOf(issue)?.Select(blocker => blocker.IssueNumber).ToList() ?? [],
            AwaitsPostmortem: IssueLifecyclePath.AwaitsPostmortem(issue, latestPostmortem, postmortems.Now),
            ConflictWaitsFor: conflictWaits.TryGetValue((issue.MonitoredRepositoryId, issue.IssueNumber), out int holder)
                ? holder
                : null,
            PullRequestMarkedReady: issue.IsPullRequestMarkedReady);
    }

    private static string? QuestionPostStatusName(Issue issue) =>
        (issue as AwaitingInputIssue)?.QuestionPost switch
        {
            null => null,
            QuestionPost.Posted => IssueSummary.QuestionPostPosted,
            QuestionPost.Failed => IssueSummary.QuestionPostFailed,
            _ => IssueSummary.QuestionPostPending,
        };

    private static LifecycleStepInfo ToStepInfo(LifecyclePathStep step) =>
        new(
            IssueLifecycleStepTokens.ToToken(step.Step),
            LifecycleActorName(step.Actor),
            LifecycleStatusName(step.Status),
            step.Phase is { } phase ? LifecyclePhaseName(phase) : null);

    private static string LifecycleActorName(LifecycleActor actor) =>
        actor switch
        {
            LifecycleActor.Claude => LifecycleStepInfo.ClaudeActor,
            LifecycleActor.Code => LifecycleStepInfo.CodeActor,
            LifecycleActor.Person => LifecycleStepInfo.PersonActor,
            _ => throw new InvalidOperationException($"Unknown lifecycle actor: {actor}"),
        };

    private static string LifecycleStatusName(LifecycleStepStatus status) =>
        status switch
        {
            LifecycleStepStatus.Done => LifecycleStepInfo.DoneStatus,
            LifecycleStepStatus.Current => LifecycleStepInfo.CurrentStatus,
            LifecycleStepStatus.Upcoming => LifecycleStepInfo.UpcomingStatus,
            LifecycleStepStatus.Off => LifecycleStepInfo.OffStatus,
            LifecycleStepStatus.Skipped => LifecycleStepInfo.SkippedStatus,
            _ => throw new InvalidOperationException($"Unknown lifecycle step status: {status}"),
        };

    private static string LifecyclePhaseName(LifecyclePhase phase) =>
        phase switch
        {
            LifecyclePhase.Waiting => LifecycleStepInfo.WaitingPhase,
            LifecyclePhase.Preparing => LifecycleStepInfo.PreparingPhase,
            LifecyclePhase.Running => LifecycleStepInfo.RunningPhase,
            LifecyclePhase.NeedsYou => LifecycleStepInfo.NeedsYouPhase,
            LifecyclePhase.Failed => LifecycleStepInfo.FailedPhase,
            LifecyclePhase.Retrying => LifecycleStepInfo.RetryingPhase,
            _ => throw new InvalidOperationException($"Unknown lifecycle phase: {phase}"),
        };

    private static string StageName(IssueStage stage) =>
        stage switch
        {
            IssueStage.Triage => IssueSummary.TriageStage,
            IssueStage.Implement => IssueSummary.ImplementStage,
            IssueStage.Review => IssueSummary.ReviewStage,
            IssueStage.Merge => IssueSummary.MergeStage,
            IssueStage.Done => IssueSummary.DoneStage,
            _ => throw new InvalidOperationException($"Unknown issue stage: {stage}"),
        };

    private static string? RunKindName(RunKind? runKind) =>
        runKind switch
        {
            RunKind.Triage => IssueSummary.TriageRunKind,
            RunKind.Fresh => IssueSummary.FreshRunKind,
            RunKind.Continuation => IssueSummary.ContinuationRunKind,
            RunKind.ReviewFix => IssueSummary.ReviewFixRunKind,
            RunKind.ChecksFix => IssueSummary.ChecksFixRunKind,
            RunKind.ConflictFix => IssueSummary.ConflictFixRunKind,
            RunKind.InputResume => IssueSummary.InputResumeRunKind,
            RunKind.Review => IssueSummary.ReviewRunKind,
            RunKind.FindingsFix => IssueSummary.FindingsFixRunKind,
            null => null,
            _ => throw new InvalidOperationException($"Unknown run kind: {runKind}"),
        };

    private static string? GetFailureCategory(Issue issue) =>
        issue switch
        {
            FailedIssue failed => failed.FailureCategory.Value,
            ContinuableFailedIssue continuableFailed => continuableFailed.FailureCategory.Value,
            RevisionFailedIssue revisionFailed => revisionFailed.FailureCategory.Value,
            TriageFailedIssue triageFailed => triageFailed.FailureCategory.Value,
            ReviewFailedIssue reviewFailed => reviewFailed.FailureCategory.Value,
            _ => null,
        };

    private static string? GetRevisionTriggerKind(Issue issue) =>
        issue switch
        {
            RevisionQueuedIssue revisionQueued => revisionQueued.Trigger.Discriminator,
            RevisionInProgressIssue revisionInProgress => revisionInProgress.Trigger.Discriminator,
            RevisionFailedIssue revisionFailed => revisionFailed.Trigger.Discriminator,
            RevisionBlockedIssue revisionBlocked => revisionBlocked.Trigger.Discriminator,
            _ => null,
        };

    private static string? GetChecksOutcomeDiscriminator(Issue issue) =>
        issue switch
        {
            ReviewIssue review => review.ChecksOutcome.Discriminator,
            _ => null,
        };

    private static RebaseOutcome? GetRebaseOutcome(Issue issue) =>
        issue switch
        {
            ReviewIssue review => review.RebaseOutcome,
            ChecksPendingIssue checksPending => checksPending.RebaseOutcome,
            MergePendingIssue mergePending => mergePending.RebaseOutcome,
            _ => null,
        };

    private static MergeOutcome? GetMergeOutcome(Issue issue) =>
        issue switch
        {
            ReviewIssue review => review.MergeOutcome,
            _ => null,
        };

    public async Task<Result<IssueDetail>> GetIssueDetailAsync(
        IssueId issueId,
        CancellationToken cancellationToken)
    {
        // Full entity load is required here — EF cannot translate the is-pattern discriminator
        // matching used in BuildStateDetails into SQL, so projection is not feasible.
        Issue? issue = await db.Set<Issue>()
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == issueId, cancellationToken);

        if (issue is null)
        {
            return Result<IssueDetail>.Fail(IssueErrors.NotFound(issueId));
        }

        HashSet<MonitoredRepositoryId> repoIds = [issue.MonitoredRepositoryId];
        IReadOnlyDictionary<MonitoredRepositoryId, RepositoryDisplayInfo> displayInfos = await slugQueries.GetRepositoryDisplayInfoAsync(
            repoIds,
            cancellationToken);

        string repositorySlug = displayInfos.TryGetValue(issue.MonitoredRepositoryId, out RepositoryDisplayInfo? displayInfo)
            ? displayInfo.Slug
            : string.Empty;

        string state = GetStateDiscriminator(issue);

        TransientRetryDetails? transientRetry = await BuildTransientRetryDetailsAsync(issue, cancellationToken);
        IssueStateDetails? stateDetails = await WithCatchUpAsync(
            issue,
            BuildStateDetails(issue, transientRetry),
            cancellationToken);
        stateDetails = await WithConflictWaitAsync(issue, stateDetails, cancellationToken);
        stateDetails = await WithReminderDueAsync(issue, stateDetails, cancellationToken);
        stateDetails = WithLatestReview(issue, stateDetails);
        IssueSummary summary = await BuildSummaryAsync(issue, cancellationToken);
        (IReadOnlyList<RevertedFileOfferDetails> offers, RevertedFileRestoreDetails? restore) =
            await BuildRevertedFilesAsync(issue, cancellationToken);
        ChecksRunDetails? checksRun = await BuildChecksRunAsync(issue, cancellationToken);

        return new IssueDetail(
            Id: issue.Id.Value,
            IssueNumber: issue.IssueNumber,
            Title: issue.Title,
            State: state,
            RepositorySlug: repositorySlug,
            DetectedAt: issue.DetectedAt,
            Url: issue.Url.Value.ToString(),
            Author: issue.Author.Value,
            Labels: issue.Labels,
            StateDetails: stateDetails,
            Kind: BuildKindDetails(issue),
            Triage: BuildTriageDetails(issue),
            Clarifications: BuildClarificationDetails(issue),
            RunKind: RunKindName(issue.RunKind),
            ImplementDemand: issue.TriageVerdict is TriageVerdict.Ready ? issue.ImplementDemand : null,
            DemandReason: (issue.TriageVerdict as TriageVerdict.Ready)?.DemandReason,
            DemandEscalated: issue.DemandEscalated,
            Summary: summary,
            RevertedFileOffers: offers,
            RevertedFileRestore: restore,
            ChecksRun: checksRun);
    }

    /// <summary>
    /// The Checks Run behind the issue's checks verdict, read only for a repository whose checks Foundry runs (the
    /// source the checks gate reads, ADR 0146). A verdict bound to a head (ADR 0106) shows that head's run; in
    /// <c>checks_pending</c> and <c>merge_pending</c> no head is stored, so the issue's newest run is shown.
    /// </summary>
    private async Task<ChecksRunDetails?> BuildChecksRunAsync(Issue issue, CancellationToken cancellationToken)
    {
        if (issue is not (ReviewIssue or MarkReadyPendingIssue or ChecksPendingIssue or MergePendingIssue))
        {
            return null;
        }

        IReadOnlyDictionary<MonitoredRepositoryId, RepositoryLifecycleSettings> settings =
            await lifecycleSettingsQueries.GetLifecycleSettingsAsync(
                new HashSet<MonitoredRepositoryId> { issue.MonitoredRepositoryId },
                cancellationToken);

        if (!settings.TryGetValue(issue.MonitoredRepositoryId, out RepositoryLifecycleSettings? repositorySettings)
            || !repositorySettings.ChecksRunByFoundry)
        {
            return null;
        }

        string? verifiedHead = issue switch
        {
            ReviewIssue review => review.VerifiedHeadSha,
            MarkReadyPendingIssue markReady => markReady.VerifiedHeadSha,
            _ => null,
        };

        ChecksRunSnapshot? run = issue is ReviewIssue or MarkReadyPendingIssue
            ? verifiedHead is null
                ? null
                : await checksRunQueries.FindAsync(issue.MonitoredRepositoryId, verifiedHead, cancellationToken)
            : await checksRunQueries.FindNewestAsync(issue.MonitoredRepositoryId, issue.IssueNumber, cancellationToken);

        return run?.State switch
        {
            null => null,
            ChecksRunState.Queued => QueuedRun(run, await BuildChecksRunWaitAsync(run.Id, cancellationToken)),
            ChecksRunState.Running running => new ChecksRunDetails(
                run.HeadCommit,
                ChecksRunDetails.RunningState,
                running.StartedAt,
                Result: null,
                ExitCode: null,
                Fault: null,
                DurationSeconds: null,
                LogTail: null,
                Wait: null),
            ChecksRunState.Finished finished => new ChecksRunDetails(
                run.HeadCommit,
                ChecksRunDetails.FinishedState,
                finished.FinishedAt - finished.Duration,
                ResultToken(finished.Result),
                (finished.Result as ChecksRunResult.Failed)?.ExitCode,
                (finished.Result as ChecksRunResult.CouldNotRun)?.Fault is { } fault ? FaultToken(fault) : null,
                (int)Math.Round(finished.Duration.TotalSeconds),
                finished.LogTail,
                Wait: null),
            _ => throw new InvalidOperationException($"Unknown checks run state {run.State.GetType().Name}."),
        };
    }

    private static ChecksRunDetails QueuedRun(ChecksRunSnapshot run, ChecksRunWaitDetails? wait) =>
        new(
            run.HeadCommit,
            ChecksRunDetails.QueuedState,
            StartedAt: null,
            Result: null,
            ExitCode: null,
            Fault: null,
            DurationSeconds: null,
            LogTail: null,
            wait);

    private async Task<ChecksRunWaitDetails?> BuildChecksRunWaitAsync(ChecksRunId id, CancellationToken cancellationToken)
    {
        ChecksRunWait? wait = await checksRunWaitQueries.GetWaitAsync(id, cancellationToken);

        switch (wait)
        {
            case null:
                return null;
            case ChecksRunWait.ChecksRun other:
                MonitoredRepositoryId otherRepositoryId = MonitoredRepositoryId.From(other.RepositoryId);
                IReadOnlyDictionary<MonitoredRepositoryId, RepositoryDisplayInfo> infos =
                    await slugQueries.GetRepositoryDisplayInfoAsync(
                        new HashSet<MonitoredRepositoryId> { otherRepositoryId },
                        cancellationToken);
                return new ChecksRunWaitDetails(
                    ChecksRunWaitDetails.ChecksRunReason,
                    infos.TryGetValue(otherRepositoryId, out RepositoryDisplayInfo? info) ? info.Slug : null,
                    other.IssueNumber);
            default:
                return new ChecksRunWaitDetails(WaitToken(wait), RepositorySlug: null, IssueNumber: null);
        }
    }

    private static string WaitToken(ChecksRunWait wait) =>
        wait switch
        {
            ChecksRunWait.Docker => ChecksRunWaitDetails.DockerReason,
            ChecksRunWait.WorkerImage => ChecksRunWaitDetails.WorkerImageReason,
            ChecksRunWait.ProviderHost => ChecksRunWaitDetails.ProviderHostReason,
            ChecksRunWait.StartingShortly => ChecksRunWaitDetails.StartingShortlyReason,
            _ => throw new InvalidOperationException($"Unknown checks run wait {wait.GetType().Name}."),
        };

    private static string ResultToken(ChecksRunResult result) =>
        result switch
        {
            ChecksRunResult.Passed => ChecksRunDetails.PassedResult,
            ChecksRunResult.Failed => ChecksRunDetails.FailedResult,
            ChecksRunResult.CouldNotRun => ChecksRunDetails.CouldNotRunResult,
            ChecksRunResult.NoChecksScript => ChecksRunDetails.NoChecksScriptResult,
            _ => throw new InvalidOperationException($"Unknown checks run result {result.GetType().Name}."),
        };

    private static string FaultToken(ChecksRunFault fault) =>
        fault switch
        {
            ChecksRunFault.CommandNotFound => "command_not_found",
            ChecksRunFault.OutOfMemory => "out_of_memory",
            ChecksRunFault.ContainerFailed => "container_failed",
            ChecksRunFault.BundleFailed => "bundle_failed",
            ChecksRunFault.SetupFailed => "setup_failed",
            ChecksRunFault.DaemonFailed => "daemon_failed",
            ChecksRunFault.NoResult => "no_result",
            _ => throw new InvalidOperationException($"Unknown checks run fault {fault}."),
        };

    /// <summary>
    /// What a person can allow of the files the Diff gate reverted, and how their newest request stands. Only a
    /// <c>review</c> issue offers files: elsewhere a request could not be made, so nothing is shown.
    /// </summary>
    private async Task<(IReadOnlyList<RevertedFileOfferDetails> Offers, RevertedFileRestoreDetails? Restore)> BuildRevertedFilesAsync(
        Issue issue,
        CancellationToken cancellationToken)
    {
        if (issue is not ReviewIssue review)
        {
            return ([], null);
        }

        IReadOnlyList<RevertedFileOffer> offers = await RevertedFileOffers.OfAsync(
            review,
            revertedFileRestoreQueries,
            cancellationToken);
        RevertedFileRestoreStatus status = await revertedFileRestoreQueries.GetAsync(
            review.MonitoredRepositoryId,
            review.IssueNumber,
            cancellationToken);

        return (
            [.. offers.Select(offer => new RevertedFileOfferDetails(offer.Path, offer.Reason, offer.SizeBytes, offer.Sha256, offer.FileUrl))],
            BuildRestoreDetails(status));
    }

    private static RevertedFileRestoreDetails? BuildRestoreDetails(RevertedFileRestoreStatus status) =>
        status switch
        {
            RevertedFileRestoreStatus.None => null,
            RevertedFileRestoreStatus.Pending pending => new RevertedFileRestoreDetails.Pending(pending.RequestedAt, pending.Files),
            RevertedFileRestoreStatus.Refused refused => new RevertedFileRestoreDetails.Refused(
                [.. refused.Reasons.Select(refusal => new RevertedFileRestoreReasonDetails(RefusalToken(refusal.Reason), refusal.Path))]),
            RevertedFileRestoreStatus.Failed => new RevertedFileRestoreDetails.Failed([]),
            _ => throw new InvalidOperationException($"Unknown restore status {status.GetType().Name}."),
        };

    private static string RefusalToken(RevertedFileRestoreRefusalReason reason) =>
        reason switch
        {
            RevertedFileRestoreRefusalReason.BlobUnreachable => RevertedFileRestoreReasonDetails.BlobUnreachableReason,
            RevertedFileRestoreRefusalReason.PathChanged => RevertedFileRestoreReasonDetails.PathChangedReason,
            RevertedFileRestoreRefusalReason.StaleHead => RevertedFileRestoreReasonDetails.StaleHeadReason,
            _ => throw new InvalidOperationException($"Unknown restore refusal reason {reason}."),
        };

    /// <summary>
    /// Adds when a posted question's reminder is due, computed as the awaiting-input step computes it. Only a posted
    /// question reads the reminder delay setting.
    /// </summary>
    private async Task<IssueStateDetails?> WithReminderDueAsync(
        Issue issue,
        IssueStateDetails? stateDetails,
        CancellationToken cancellationToken)
    {
        if (issue is not AwaitingInputIssue { QuestionPost: QuestionPost.Posted posted } awaiting
            || stateDetails?.AwaitingInput is not { } awaitingInput)
        {
            return stateDetails;
        }

        TimeSpan reminderDelay = await globalSettingsQueries.GetAwaitingInputReminderDelayAsync(cancellationToken);

        return stateDetails with
        {
            AwaitingInput = awaitingInput with { ReminderDueAt = awaiting.Reminder.DueAt(posted.PostedAt, reminderDelay) },
        };
    }

    /// <summary>
    /// Adds the run of the issue's latest review verdict (ADR 0113). It outlives the review states: during a findings
    /// fix the current run is the fix run, while the verdict that explains it belongs to the review run.
    /// </summary>
    private static IssueStateDetails? WithLatestReview(Issue issue, IssueStateDetails? stateDetails)
    {
        if (issue.LatestReview is not { } latestReview)
        {
            return stateDetails;
        }

        IssueStateDetails details = stateDetails ?? new IssueStateDetails(
            WorkerRunId: null,
            BranchName: null,
            FeedbackCutoffAt: null,
            FailureReason: null,
            FailedAt: null,
            CompletedAt: null,
            BlockedBy: null,
            TransientRetry: null);

        return details with { ReviewRunId = latestReview.RunId.Value };
    }

    private static List<ClarificationDetails> BuildClarificationDetails(Issue issue) =>
        [.. issue.Clarifications.Select(round => round switch
        {
            Clarification.Asked asked => new ClarificationDetails(
                asked.Questions,
                asked.Input is null ? null : [.. asked.Input.Parts.Select(part => BuildInputPartDetails(issue.Url, part))],
                asked.AskedAt,
                asked.AnsweredAt,
                BuildDecisionDetails(asked.Decisions),
                Feedback: null),
            Clarification.Decided decided => new ClarificationDetails(
                Questions: [],
                Input: null,
                AskedAt: decided.DecidedAt,
                AnsweredAt: null,
                BuildDecisionDetails(decided.Decisions),
                Feedback: null),
            Clarification.Requested requested => new ClarificationDetails(
                Questions: [],
                Input: null,
                AskedAt: requested.ReceivedAt,
                AnsweredAt: null,
                Decisions: [],
                new ClarificationFeedbackDetails(
                    [.. requested.Comments.Select(comment => new ReviewCommentDetails(comment.Body, comment.FilePath, comment.Line))],
                    requested.OmittedCommentCount)),
            _ => throw new InvalidOperationException($"Unknown clarification round {round.GetType().Name}."),
        })];

    internal static List<ClarificationDecisionDetails> BuildDecisionDetails(IReadOnlyList<TriageDecision> decisions) =>
        [.. decisions.Select(decision => new ClarificationDecisionDetails(
            decision.Question,
            decision.Decision,
            decision.Ground switch
            {
                TriageDecisionGround.SettledBusiness => ClarificationDecisionDetails.SettledBusinessGround,
                TriageDecisionGround.ImplementationDetail => ClarificationDecisionDetails.ImplementationDetailGround,
                _ => throw new InvalidOperationException($"Unknown triage decision ground {decision.Ground}."),
            },
            decision.Evidence))];

    internal static InputPartDetails BuildInputPartDetails(ProviderUrl issueUrl, InputPart part) =>
        part switch
        {
            InputPart.Comments comments => new InputPartDetails.Comments(comments.Text),
            InputPart.DescriptionEdited => new InputPartDetails.DescriptionEdited(),
            InputPart.BranchUpdated branchUpdated => new InputPartDetails.BranchUpdated(
                branchUpdated.FromSha,
                branchUpdated.ToSha,
                branchUpdated.FromSha is { } fromSha
                    ? ProviderWebUrl.Compare(issueUrl, fromSha, branchUpdated.ToSha)
                    : ProviderWebUrl.Commit(issueUrl, branchUpdated.ToSha)),
            InputPart.ContinuedWithoutAnswer => new InputPartDetails.ContinuedWithoutAnswer(),
            _ => throw new InvalidOperationException($"Unknown input part {part.GetType().Name}."),
        };

    /// <summary>
    /// Adds the catch-up fields (ADR 0111) from the issue's catch-up queue entry: the round while a catch-up has
    /// started (rebasing or checking for one, or back in merge-pending), and the queue position while a merge-pending
    /// issue waits for its catch-up. Only those states read the queue.
    /// </summary>
    private async Task<IssueStateDetails?> WithCatchUpAsync(
        Issue issue,
        IssueStateDetails? stateDetails,
        CancellationToken cancellationToken)
    {
        bool catchingUp = issue switch
        {
            RebasePendingIssue rebasePending => rebasePending.Reason is RebasePendingReason.CatchUp,
            ChecksPendingIssue checksPending => checksPending.Reason is ChecksPendingReason.CatchUp,
            MergePendingIssue => true,
            _ => false,
        };
        if (stateDetails is null || !catchingUp)
        {
            return stateDetails;
        }

        MergeQueueEntry? entry = await mergeQueueQueries.GetQueueEntryAsync(
            issue.MonitoredRepositoryId,
            issue.IssueNumber,
            cancellationToken);
        if (entry is null)
        {
            return stateDetails;
        }

        bool roundStarted = entry.CatchUpRounds > 0;
        return stateDetails with
        {
            CatchUpRound = roundStarted ? entry.CatchUpRounds : null,
            CatchUpRoundLimit = roundStarted ? entry.CatchUpRoundLimit : null,
            MergeWait = issue is MergePendingIssue && entry.Wait is { } wait
                ? new MergeWaitDetails(wait.Position, wait.WaitingForIssueNumber)
                : null,
        };
    }

    private async Task<IssueStateDetails?> WithConflictWaitAsync(
        Issue issue,
        IssueStateDetails? stateDetails,
        CancellationToken cancellationToken)
    {
        if (stateDetails is null || issue is not ReviewIssue review)
        {
            return stateDetails;
        }

        int? waitsFor = await reviewConflictQueries.GetConflictWaitsForAsync(
            review.MonitoredRepositoryId,
            review.IssueNumber,
            review.VerifiedHeadSha,
            cancellationToken);
        return stateDetails with { ConflictWaitsFor = waitsFor };
    }

    private static string GetStateDiscriminator(Issue issue) =>
        issue switch
        {
            DetectedIssue => "detected",
            FreshQueuedIssue => "queued",
            BlockedIssue => "blocked",
            TriageBlockedIssue => "triage_blocked",
            InProgressIssue => "in_progress",
            ReviewIssue => "review",
            UnchangedIssue => "unchanged",
            FailedIssue => "failed",
            ContinuableFailedIssue => "continuable_failed",
            ContinuationQueuedIssue => "continuation_queued",
            CompletedIssue => "completed",
            RevisionQueuedIssue => "revision_queued",
            RevisionInProgressIssue => "revision_in_progress",
            RevisionFailedIssue => "revision_failed",
            ChecksPendingIssue => "checks_pending",
            RebasePendingIssue => "rebase_pending",
            MergePendingIssue => "merge_pending",
            MarkReadyPendingIssue => "mark_ready_pending",
            AwaitingInputIssue => "awaiting_input",
            TriageQueuedIssue => "triage_queued",
            TriageInProgressIssue => "triage_in_progress",
            TriageFailedIssue => "triage_failed",
            PublishFailedIssue => "publish_failed",
            PublishBlockedIssue => "publish_blocked",
            BranchDivergedIssue => "branch_diverged",
            ReviewQueuedIssue => "review_queued",
            ReviewInProgressIssue => "review_in_progress",
            ReviewFailedIssue => "review_failed",
            RevisionBlockedIssue => "revision_blocked",
            ContinuationBlockedIssue => "continuation_blocked",
            _ => throw new InvalidOperationException($"Unknown issue type: {issue.GetType().Name}")
        };

    private async Task<TransientRetryDetails?> BuildTransientRetryDetailsAsync(
        Issue issue,
        CancellationToken cancellationToken)
    {
        // The latest failure's category decides the schedule for the whole streak.
        if (issue is not IAutoRetryableFailedState failure
            || failure.FailureCategory.AutomaticRetry is not AutomaticRetrySchedule schedule)
        {
            return null;
        }

        // Retrieve the count of consecutive auto-retryable runs from the worker run store.
        // Returns 0 when the worker-run row is not yet visible (e.g. write not yet committed).
        int consecutiveRuns = await workerRunQueries.CountConsecutiveTransientRunsAsync(
            issue.Id.Value,
            schedule.MaxRetries,
            cancellationToken);

        // Guard: worker-run row not yet visible — surface no retry block rather than "Attempt 0 of N".
        if (consecutiveRuns <= 0)
        {
            return null;
        }

        bool isExhausted = schedule.IsExhausted(consecutiveRuns);

        // EF SQLite provider normalizes FailedAt to UTC — the derived NextAttemptDueAt relies on this.
        return new TransientRetryDetails(
            AttemptNumber: consecutiveRuns,
            MaxAttempts: schedule.MaxRetries,
            IsExhausted: isExhausted,
            NextAttemptDueAt: isExhausted ? null : failure.FailedAt + schedule.BackoffAfter(consecutiveRuns));
    }

    private static IssueKindDetails BuildKindDetails(Issue issue) =>
        issue.KindClassification switch
        {
            KindClassification.Labelled labelled => new IssueKindDetails(
                IssueKindDetails.LabelledSource,
                labelled.Kind.Value,
                issue.ConflictingTriageKind?.Value),
            KindClassification.Triaged triaged => new IssueKindDetails(IssueKindDetails.TriagedSource, triaged.Kind.Value, null),
            _ => new IssueKindDetails(IssueKindDetails.UnclassifiedSource, null, null),
        };

    private static TriageVerdictDetails? BuildTriageDetails(Issue issue) =>
        issue.TriageVerdict switch
        {
            TriageVerdict.Ready ready => new TriageVerdictDetails(
                TriageVerdictDetails.ReadyOutcome,
                ready.Kind.Value,
                [],
                ready.DecidedAt,
                ready.Screenshots switch
                {
                    ScreenshotRequirement.Required => TriageVerdictDetails.RequiredScreenshots,
                    ScreenshotRequirement.None => TriageVerdictDetails.NoScreenshots,
                    _ => throw new System.Diagnostics.UnreachableException($"Unknown ScreenshotRequirement: {ready.Screenshots}"),
                },
                ready.ScreenshotsReason),
            TriageVerdict.NeedsInput needsInput => new TriageVerdictDetails(
                TriageVerdictDetails.NeedsInputOutcome,
                needsInput.Kind.Value,
                [.. needsInput.Questions.Select(q => q.Question)],
                needsInput.DecidedAt),
            TriageVerdict.Blocked blocked => new TriageVerdictDetails(
                TriageVerdictDetails.BlockedOutcome,
                blocked.Kind.Value,
                [],
                blocked.DecidedAt),
            _ => null,
        };

    private static string ResumeTargetName(ResumeTarget target) =>
        target switch
        {
            ResumeTarget.Revision => "revision",
            ResumeTarget.Continuation => "continuation",
            ResumeTarget.Retriage => "retriage",
            _ => "fresh",
        };

    private static AwaitingInputDetails BuildAwaitingInputDetails(AwaitingInputIssue issue) =>
        issue.QuestionPost switch
        {
            QuestionPost.Posted posted => new AwaitingInputDetails(
                issue.Questions,
                "posted",
                posted.PostedAt,
                posted.CommentUrl,
                PostFailureReason: null,
                NextPostAttemptAt: null,
                ResumeTargetName(issue.ResumeTarget),
                issue.Reminder is QuestionReminder.Sent sent ? sent.SentAt : null,
                ReminderDueAt: null),
            QuestionPost.Failed failed => new AwaitingInputDetails(
                issue.Questions,
                "failed",
                PostedAt: null,
                CommentUrl: null,
                failed.Reason,
                failed.NextAttemptAt,
                ResumeTargetName(issue.ResumeTarget),
                ReminderSentAt: null,
                ReminderDueAt: null),
            _ => new AwaitingInputDetails(
                issue.Questions,
                "pending",
                PostedAt: null,
                CommentUrl: null,
                PostFailureReason: null,
                NextPostAttemptAt: null,
                ResumeTargetName(issue.ResumeTarget),
                ReminderSentAt: null,
                ReminderDueAt: null),
        };

    // The one source of an issue's served blockers, for both the summary row and the detail pane: an issue lists them
    // only in a state that waits on them.
    private static List<BlockerDetails>? BlockersOf(Issue issue)
    {
        if (issue is not (BlockedIssue or TriageBlockedIssue or RevisionBlockedIssue or ContinuationBlockedIssue))
        {
            return null;
        }

        TriageVerdict.Blocked? verdict = issue.TriageVerdict as TriageVerdict.Blocked;
        return [.. issue.BlockedBy.Select(number => new BlockerDetails(number, verdict?.ReasonFor(number)))];
    }

    internal static IssueStateDetails? BuildStateDetails(Issue issue, TransientRetryDetails? transientRetry) =>
        issue switch
        {
            BlockedIssue blocked => new IssueStateDetails(
                WorkerRunId: null,
                BranchName: null,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: BlockersOf(blocked),
                TransientRetry: null),

            TriageBlockedIssue triageBlocked => new IssueStateDetails(
                WorkerRunId: null,
                BranchName: null,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: BlockersOf(triageBlocked),
                TransientRetry: null),

            RevisionBlockedIssue revisionBlocked => new IssueStateDetails(
                WorkerRunId: null,
                BranchName: revisionBlocked.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: BlockersOf(revisionBlocked),
                TransientRetry: null,
                RevisionTriggerKind: revisionBlocked.Trigger.Discriminator,
                ChecksFixAttempts: revisionBlocked.ChecksFixAttempts,
                RebaseConflictAttempts: revisionBlocked.RebaseConflictAttempts),

            ContinuationBlockedIssue continuationBlocked => new IssueStateDetails(
                WorkerRunId: null,
                BranchName: continuationBlocked.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: BlockersOf(continuationBlocked),
                TransientRetry: null),

            InProgressIssue inProgress => new IssueStateDetails(
                WorkerRunId: inProgress.WorkerRunId.Value,
                BranchName: null,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null),

            ReviewIssue review => new IssueStateDetails(
                WorkerRunId: review.WorkerRunId.Value,
                BranchName: review.BranchName,
                FeedbackCutoffAt: review.FeedbackCutoffAt,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                ChecksOutcome: review.ChecksOutcome.Discriminator,
                FailingChecks: review.ChecksOutcome switch
                {
                    ChecksOutcome.StillFailing sf => sf.FailingChecks,
                    ChecksOutcome.InfrastructureFailed inf => inf.FailingChecks,
                    _ => null,
                },
                RebaseOutcome: review.RebaseOutcome?.Discriminator,
                RebaseSkippedReason: (review.RebaseOutcome as RebaseOutcome.Skipped)?.Reason,
                MergeOutcome: review.MergeOutcome?.Discriminator,
                MergeSkippedReason: (review.MergeOutcome as MergeOutcome.Skipped)?.Reason,
                ReviewOutcome: review.ReviewOutcome?.Discriminator,
                ReviewSkippedReason: (review.ReviewOutcome as ReviewOutcome.Skipped)?.Reason,
                VerifiedHeadSha: review.VerifiedHeadSha),

            UnchangedIssue unchanged => new IssueStateDetails(
                WorkerRunId: unchanged.WorkerRunId.Value,
                BranchName: null,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null),

            FailedIssue failed => new IssueStateDetails(
                WorkerRunId: failed.WorkerRunId.Value,
                BranchName: null,
                FeedbackCutoffAt: null,
                FailureReason: failed.FailureReason,
                FailedAt: failed.FailedAt,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: transientRetry),

            CompletedIssue completed => new IssueStateDetails(
                WorkerRunId: null,
                BranchName: completed.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: completed.CompletedAt,
                BlockedBy: null,
                TransientRetry: null),

            RevisionQueuedIssue revisionQueued => new IssueStateDetails(
                WorkerRunId: null,
                BranchName: revisionQueued.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                RevisionTriggerKind: revisionQueued.Trigger.Discriminator,
                ChecksFixAttempts: revisionQueued.ChecksFixAttempts,
                RebaseConflictAttempts: revisionQueued.RebaseConflictAttempts),

            RevisionInProgressIssue revisionInProgress => new IssueStateDetails(
                WorkerRunId: revisionInProgress.WorkerRunId.Value,
                BranchName: revisionInProgress.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                RevisionTriggerKind: revisionInProgress.Trigger.Discriminator,
                ChecksFixAttempts: revisionInProgress.ChecksFixAttempts,
                RebaseConflictAttempts: revisionInProgress.RebaseConflictAttempts),

            RevisionFailedIssue revisionFailed => new IssueStateDetails(
                WorkerRunId: revisionFailed.WorkerRunId.Value,
                BranchName: revisionFailed.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: revisionFailed.FailureReason,
                FailedAt: revisionFailed.FailedAt,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: transientRetry,
                RevisionTriggerKind: revisionFailed.Trigger.Discriminator,
                ChecksFixAttempts: revisionFailed.ChecksFixAttempts,
                RebaseConflictAttempts: revisionFailed.RebaseConflictAttempts),

            ContinuableFailedIssue continuableFailed => new IssueStateDetails(
                WorkerRunId: continuableFailed.WorkerRunId?.Value,
                BranchName: continuableFailed.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: continuableFailed.FailureReason,
                FailedAt: continuableFailed.FailedAt,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: transientRetry),

            ContinuationQueuedIssue continuationQueued => new IssueStateDetails(
                WorkerRunId: null,
                BranchName: continuationQueued.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null),

            ChecksPendingIssue checksPending => new IssueStateDetails(
                WorkerRunId: checksPending.WorkerRunId.Value,
                BranchName: checksPending.BranchName,
                FeedbackCutoffAt: checksPending.FeedbackCutoffAt,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                RebaseOutcome: checksPending.RebaseOutcome?.Discriminator,
                RebaseSkippedReason: (checksPending.RebaseOutcome as RebaseOutcome.Skipped)?.Reason,
                ChecksPendingReason: checksPending.Reason.Discriminator,
                BeforeReadyRounds: checksPending.Reason is ChecksPendingReason.BeforeReady
                    ? checksPending.BeforeReadyRounds
                    : null,
                BeforeReadyRoundLimit: checksPending.Reason is ChecksPendingReason.BeforeReady
                    ? Issue.MaxBeforeReadyRounds
                    : null),

            RebasePendingIssue rebasePending => new IssueStateDetails(
                WorkerRunId: rebasePending.WorkerRunId.Value,
                BranchName: rebasePending.BranchName,
                FeedbackCutoffAt: rebasePending.FeedbackCutoffAt,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                RebasePendingReason: rebasePending.Reason.Discriminator,
                BeforeReadyRounds: rebasePending.Reason is RebasePendingReason.BeforeReady
                    ? rebasePending.BeforeReadyRounds
                    : null,
                BeforeReadyRoundLimit: rebasePending.Reason is RebasePendingReason.BeforeReady
                    ? Issue.MaxBeforeReadyRounds
                    : null),

            MergePendingIssue mergePending => new IssueStateDetails(
                WorkerRunId: mergePending.WorkerRunId.Value,
                BranchName: mergePending.BranchName,
                FeedbackCutoffAt: mergePending.FeedbackCutoffAt,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                ChecksOutcome: mergePending.ChecksOutcome.Discriminator,
                RebaseOutcome: mergePending.RebaseOutcome?.Discriminator,
                RebaseSkippedReason: (mergePending.RebaseOutcome as RebaseOutcome.Skipped)?.Reason),

            TriageInProgressIssue triageInProgress => new IssueStateDetails(
                WorkerRunId: triageInProgress.WorkerRunId.Value,
                BranchName: null,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null),

            TriageFailedIssue triageFailed => new IssueStateDetails(
                WorkerRunId: triageFailed.WorkerRunId.Value,
                BranchName: null,
                FeedbackCutoffAt: null,
                FailureReason: triageFailed.FailureReason,
                FailedAt: triageFailed.FailedAt,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: transientRetry),

            AwaitingInputIssue awaitingInput => new IssueStateDetails(
                WorkerRunId: awaitingInput.WorkerRunId.Value,
                BranchName: awaitingInput.ResumeTarget switch
                {
                    ResumeTarget.Revision revision => revision.BranchName,
                    ResumeTarget.Continuation continuation => continuation.BranchName,
                    _ => null,
                },
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                AwaitingInput: BuildAwaitingInputDetails(awaitingInput)),

            PublishFailedIssue publishFailed => new IssueStateDetails(
                WorkerRunId: publishFailed.WorkerRunId.Value,
                BranchName: publishFailed.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: publishFailed.FailureReason,
                FailedAt: publishFailed.FailedAt,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                RevisionTriggerKind: publishFailed.Trigger?.Discriminator,
                ChecksFixAttempts: publishFailed.IsRevision ? publishFailed.ChecksFixAttempts : null,
                RebaseConflictAttempts: publishFailed.IsRevision ? publishFailed.RebaseConflictAttempts : null),

            PublishBlockedIssue blocked => new IssueStateDetails(
                WorkerRunId: blocked.WorkerRunId.Value,
                BranchName: blocked.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                RevisionTriggerKind: blocked.Trigger?.Discriminator,
                ChecksFixAttempts: blocked.IsRevision ? blocked.ChecksFixAttempts : null,
                RebaseConflictAttempts: blocked.IsRevision ? blocked.RebaseConflictAttempts : null),

            BranchDivergedIssue diverged => new IssueStateDetails(
                WorkerRunId: diverged.WorkerRunId.Value,
                BranchName: diverged.BranchName,
                FeedbackCutoffAt: null,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                BranchUrl: ProviderWebUrl.Branch(diverged.Url, diverged.BranchName),
                SideBranchName: diverged.SideBranchName,
                SideBranchUrl: ProviderWebUrl.Branch(diverged.Url, diverged.SideBranchName),
                DivergenceReason: BranchDivergenceReasonTokens.ToToken(diverged.DivergenceReason)),

            ReviewFailedIssue reviewFailed => new IssueStateDetails(
                WorkerRunId: reviewFailed.WorkerRunId.Value,
                BranchName: reviewFailed.BranchName,
                FeedbackCutoffAt: reviewFailed.FeedbackCutoffAt,
                FailureReason: reviewFailed.FailureReason,
                FailedAt: reviewFailed.FailedAt,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: transientRetry,
                ChecksOutcome: reviewFailed.ChecksOutcome.Discriminator),

            IReviewStepState reviewStep => new IssueStateDetails(
                WorkerRunId: reviewStep.WorkerRunId.Value,
                BranchName: reviewStep.BranchName,
                FeedbackCutoffAt: reviewStep.FeedbackCutoffAt,
                FailureReason: null,
                FailedAt: null,
                CompletedAt: null,
                BlockedBy: null,
                TransientRetry: null,
                ChecksOutcome: reviewStep.ChecksOutcome.Discriminator),

            _ => null
        };

    public async Task<IReadOnlyList<IssueSummary>> GetActiveIssueSummariesAsync(
        MonitoredRepositoryId? repositoryId,
        IReadOnlyCollection<string>? states,
        CancellationToken cancellationToken)
    {
        bool isBoardList = states is null || states.Count == 0;
        IReadOnlyCollection<string> effectiveStates = isBoardList ? IssueStateRegistry.Active : states!;

        Expression<Func<Issue, bool>> statePredicate = BuildTypeOrPredicate(effectiveStates);

        IQueryable<Issue> query = db.Set<Issue>()
            .AsNoTracking()
            .Where(statePredicate);

        if (repositoryId is not null)
        {
            query = query.Where(i => i.MonitoredRepositoryId == repositoryId);
        }

        // No SQL ordering: queued issues require in-memory DispatchOrderKey ordering,
        // and non-queued use DetectedAt DESC. Both partitions are ordered in-memory below.
        List<Issue> issues = await query
            .ToListAsync(cancellationToken);

        DateTimeOffset now = timeProvider.GetUtcNow();

        if (isBoardList)
        {
            issues.AddRange(await GetCompletedIssuesAwaitingPostmortemAsync(repositoryId, now, cancellationToken));
        }

        return await EnrichAndOrderActiveAsync(issues, now, cancellationToken);
    }

    // A finished issue stays on the board until its post-mortem ends (DOMAIN.md § Issue Lifecycle Partition). The
    // postmortem records live in the Improvement module and can only be read by issue id, so every completed issue's id
    // is asked about in one batch, and only the issues still awaiting a post-mortem are loaded.
    private async Task<IReadOnlyList<Issue>> GetCompletedIssuesAwaitingPostmortemAsync(
        MonitoredRepositoryId? repositoryId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        IQueryable<CompletedIssue> completed = db.Set<Issue>()
            .AsNoTracking()
            .OfType<CompletedIssue>();

        if (repositoryId is not null)
        {
            completed = completed.Where(i => i.MonitoredRepositoryId == repositoryId);
        }

        List<(IssueId Id, DateTimeOffset EnteredStateAt)> candidates = (await completed
                .Select(i => new { i.Id, i.EnteredStateAt })
                .ToListAsync(cancellationToken))
            .Select(i => (i.Id, i.EnteredStateAt))
            .ToList();

        if (candidates.Count == 0)
        {
            return [];
        }

        IReadOnlyDictionary<Guid, PostmortemStatusInfo> records =
            await postmortemStatusQueries.GetLatestPostmortemStatusesAsync(
                candidates.Select(c => c.Id.Value).ToList(),
                cancellationToken);

        List<IssueId> awaitingIds = candidates
            .Where(c => IssueLifecyclePath.CompletedIssueAwaitsPostmortem(
                c.EnteredStateAt,
                records.GetValueOrDefault(c.Id.Value),
                now))
            .Select(c => c.Id)
            .ToList();

        if (awaitingIds.Count == 0)
        {
            return [];
        }

        return await db.Set<Issue>()
            .AsNoTracking()
            .Where(i => awaitingIds.Contains(i.Id))
            .ToListAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<IssueSummary>> EnrichAndOrderActiveAsync(
        List<Issue> issues,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (issues.Count == 0)
        {
            return [];
        }

        HashSet<MonitoredRepositoryId> repositoryIds = issues
            .Select(i => i.MonitoredRepositoryId)
            .ToHashSet();

        HashSet<Guid> repositoryGuids = repositoryIds
            .Select(id => id.Value)
            .ToHashSet();

        IReadOnlyDictionary<MonitoredRepositoryId, RepositoryDisplayInfo> displayInfos = await slugQueries.GetRepositoryDisplayInfoAsync(
            repositoryIds,
            cancellationToken);

        IReadOnlyList<EligibleRepository> eligibleRepositories = await eligibilityQuery.GetEligibleRepositoriesAsync(
            repositoryGuids,
            cancellationToken);

        IReadOnlyDictionary<Guid, string> eligibilityStatuses = await eligibilityQuery.GetEligibilityStatusesAsync(
            repositoryGuids,
            cancellationToken);

        List<Guid> issueIds = issues
            .Select(i => i.Id.Value)
            .ToList();

        IReadOnlyDictionary<Guid, RunAggregate> runAggregates = await workerRunQueries.GetRunAggregatesForIssuesAsync(
            issueIds,
            cancellationToken);

        // Build a position lookup: repoId → Position for eligible repos only.
        Dictionary<Guid, int> positionByRepo = eligibleRepositories
            .ToDictionary(r => r.Id, r => r.Position);

        // Fetch in-flight counts across ALL repositories — unfiltered so that a repo
        // at capacity on a per-repo dashboard view still has its real in-flight count.
        IReadOnlyDictionary<MonitoredRepositoryId, int> inFlightCounts =
            await inFlightWorkerCountQuery.GetCountsAsync(cancellationToken);

        List<QueuedIssue> queuedIssues = issues
            .OfType<QueuedIssue>()
            .ToList();

        List<Issue> nonQueuedIssues = issues
            .Where(i => i is not QueuedIssue)
            .OrderByDescending(i => i.DetectedAt)
            .ToList();

        // Partition queued issues once — single TryGetValue lookup per issue avoids
        // ContainsKey + indexer double-lookup.
        // For ineligible issues (IsEligible = false), pos defaults to 0 here, but Position is
        // not consumed for them — ineligible issues take their repository's real Position from
        // display info instead and are partitioned after all eligible queued issues.
        List<(QueuedIssue Issue, bool IsEligible, int Position)> queuedWithPosition = queuedIssues
            .Select(i => (
                Issue: i,
                IsEligible: positionByRepo.TryGetValue(i.MonitoredRepositoryId.Value, out int pos),
                Position: pos))
            .ToList();

        int globalMax = await globalSettingsQueries.GetMaxConcurrentAsync(cancellationToken);

        // Build forecast headroom: under global saturation each in-flight repo is assumed to
        // finish one worker, opening the next global slot. Below saturation this equals claim
        // headroom. Repositories absent from the eligibility list contribute no headroom and are
        // excluded — their issues go into the ineligibleQueued partition.
        DispatchHeadroom headroom = DispatchHeadroom.ForForecast(eligibleRepositories, inFlightCounts, globalMax);

        // Eligible-repo queued issues: capacity-aware order via the shared helper so the
        // dashboard sequence matches the dispatcher exactly (ADR 0074, 0025, 0067, 0141).
        // The walk places candidates whose repo has remaining headroom first, deferring saturated
        // repos to later passes. Waiting post-mortems are walked with the queued issues, as the
        // selector walks them, so they take headroom ahead of later-ranked issues; they are not
        // rendered as queued rows. Issues that never fit (all remaining repos saturated after
        // every pass) are appended in key order after the placed issues so that they still
        // render in the dispatchable array and receive a Queue Position (ADR 0067, 0074).
        List<(QueuedIssue Issue, DispatchOrderKey Key)> eligibleKeyedIssues = queuedWithPosition
            .Where(t => t.IsEligible)
            .Select(t => (t.Issue, DispatchOrderKey.For(t.Issue, t.Position)))
            .ToList();

        IReadOnlyList<WaitingPostmortemCandidate> waitingPostmortems =
            await GetWaitingPostmortemsAsync(positionByRepo, cancellationToken);

        List<(IDispatchOrderCandidate Candidate, DispatchOrderKey Key)> keyedCandidates =
        [
            .. eligibleKeyedIssues.Select(t => ((IDispatchOrderCandidate)t.Issue, t.Key)),
            .. waitingPostmortems.Select(p => (
                (IDispatchOrderCandidate)p,
                p.KeyAt(positionByRepo[p.MonitoredRepositoryId.Value]))),
        ];

        List<QueuedIssue> placed = CapacityAwareDispatchOrder.Order(keyedCandidates, headroom)
            .OfType<QueuedIssue>()
            .ToList();

        HashSet<IssueId> placedIds = placed
            .Select(i => i.Id)
            .ToHashSet();

        // Issues beyond current capacity are appended in key order so the dashboard
        // always shows the full eligible-queued set. The Queue Position ordinal is the
        // 1-based index over the complete rendered array (ADR 0067).
        List<QueuedIssue> capacityDeferred = eligibleKeyedIssues
            .Where(t => !placedIds.Contains(t.Issue.Id))
            .OrderBy(t => t.Key)
            .Select(t => t.Issue)
            .ToList();

        List<Issue> eligibleQueued = [..placed.Select(i => (Issue)i), ..capacityDeferred.Select(i => (Issue)i)];

        // Ineligible-repo queued issues sort after all eligible queued issues by the same key,
        // using each repository's real Position from display info, so they group by repository
        // and then by issue number. A repository with no display info falls back to the
        // int.MaxValue sentinel position.
        List<Issue> ineligibleQueued = queuedWithPosition
            .Where(t => !t.IsEligible)
            .OrderBy(t => DispatchOrderKey.For(
                t.Issue,
                displayInfos.TryGetValue(t.Issue.MonitoredRepositoryId, out RepositoryDisplayInfo? info)
                    ? info.Position
                    : int.MaxValue))
            .Select(t => (Issue)t.Issue)
            .ToList();

        List<Issue> orderedIssues = [..eligibleQueued, ..ineligibleQueued, ..nonQueuedIssues];

        IReadOnlyDictionary<Guid, WorkerRunPhase> runPhases = await GetRunPhasesAsync(issues, cancellationToken);
        IReadOnlySet<(MonitoredRepositoryId RepositoryId, int IssueNumber)> catchUpWaiting =
            await GetCatchUpWaitingAsync(issues, cancellationToken);
        IReadOnlyDictionary<(MonitoredRepositoryId RepositoryId, int IssueNumber), int> conflictWaits =
            await GetConflictWaitsAsync(issues, cancellationToken);
        IReadOnlyDictionary<MonitoredRepositoryId, RepositoryLifecycleSettings> lifecycleSettings =
            await lifecycleSettingsQueries.GetLifecycleSettingsAsync(repositoryIds, cancellationToken);
        PostmortemStatuses postmortems = await GetPostmortemStatusesAsync(issueIds, now, cancellationToken);
        IReadOnlySet<Guid> slotHolders =
            await workerRunQueries.GetIssueIdsWithSlotHoldingRunAsync(issueIds, cancellationToken);

        return orderedIssues
            .Select(i => ToSummary(
                i,
                displayInfos.GetValueOrDefault(i.MonitoredRepositoryId),
                eligibilityStatuses.TryGetValue(i.MonitoredRepositoryId.Value, out string? status) ? status : null,
                runAggregates,
                runPhases,
                catchUpWaiting,
                conflictWaits,
                lifecycleSettings,
                postmortems,
                slotHolders))
            .ToList();
    }

    private static Expression<Func<Issue, bool>> BuildTypeOrPredicate(IReadOnlyCollection<string> stateNames)
    {
        ParameterExpression parameter = Expression.Parameter(typeof(Issue), "i");

        Expression? body = null;
        foreach (string name in stateNames)
        {
            Type? entityType = IssueStateRegistry.GetEntityType(name);
            if (entityType is null)
            {
                continue;
            }

            // Expression.TypeIs over the TPH hierarchy is translated by EF Core to a
            // `state = '<discriminator>'` SQL filter — this is server-side, not client evaluation.
            Expression typeCheck = Expression.TypeIs(parameter, entityType);
            body = body is null ? typeCheck : Expression.OrElse(body, typeCheck);
        }

        // When no recognised names map to a type (should not happen with validated input),
        // return a predicate that matches nothing.
        body ??= Expression.Constant(false);

        return Expression.Lambda<Func<Issue, bool>>(body, parameter);
    }

    /// <summary>
    /// Returns a page of resolved issue summaries in DetectedAt DESC, Id ASC order.
    ///
    /// Cursor contract: the caller is responsible for validating the cursor via
    /// <see cref="IssueCursor.Decode"/> before calling this method. When <paramref name="cursor"/>
    /// is non-null this method assumes it is well-formed. The endpoint (step 6) validates
    /// the cursor and returns 400 on <see cref="IssueErrors.InvalidCursor"/> before calling here.
    /// </summary>
    public async Task<PagedIssues> GetResolvedIssueSummariesAsync(
        MonitoredRepositoryId? repositoryId,
        IReadOnlyCollection<string> states,
        string? cursor,
        int limit,
        CancellationToken cancellationToken)
    {
        const int DefaultLimit = 50;
        const int MaxLimit = 100;

        int effectiveLimit = limit <= 0
            ? DefaultLimit
            : Math.Min(limit, MaxLimit);

        Expression<Func<Issue, bool>> statePredicate = BuildTypeOrPredicate(states);

        IQueryable<Issue> query = db.Set<Issue>()
            .AsNoTracking()
            .Where(statePredicate);

        if (repositoryId is not null)
        {
            query = query.Where(i => i.MonitoredRepositoryId == repositoryId);
        }

        if (cursor is not null)
        {
            Result<(DateTimeOffset DetectedAt, IssueId Id)> decoded = IssueCursor.Decode(cursor);
            if (decoded is Result<(DateTimeOffset DetectedAt, IssueId Id)>.Success success)
            {
                DateTimeOffset cursorDetectedAt = success.Value.DetectedAt;
                IssueId cursorId = success.Value.Id;

                query = query.Where(i =>
                    i.DetectedAt < cursorDetectedAt
                    || (i.DetectedAt == cursorDetectedAt && i.Id > cursorId));
            }
        }

        List<Issue> issues = await query
            .OrderByDescending(i => i.DetectedAt)
            .ThenBy(i => i.Id)
            .Take(effectiveLimit + 1)
            .ToListAsync(cancellationToken);

        bool hasNextPage = issues.Count > effectiveLimit;
        List<Issue> pageIssues = hasNextPage
            ? issues.Take(effectiveLimit).ToList()
            : issues;

        IReadOnlyList<IssueSummary> summaries = await EnrichAsync(pageIssues, cancellationToken);

        string? nextCursor = null;
        if (hasNextPage && summaries.Count > 0)
        {
            Issue lastIssue = pageIssues[^1];
            nextCursor = IssueCursor.Encode(lastIssue.DetectedAt, lastIssue.Id);
        }

        return new PagedIssues(summaries, nextCursor);
    }

    public async Task<IssueStateCounts> GetIssueStateCountsAsync(
        MonitoredRepositoryId? repositoryId,
        CancellationToken cancellationToken)
    {
        IQueryable<Issue> query = db.Set<Issue>()
            .AsNoTracking();

        if (repositoryId is not null)
        {
            query = query.Where(i => i.MonitoredRepositoryId == repositoryId);
        }

        List<StateCountRow> rows = await query
            .GroupBy(i => EF.Property<string>(i, "state"))
            .Select(g => new StateCountRow(g.Key, g.Count()))
            .ToListAsync(cancellationToken);

        Dictionary<string, int> counts = IssueStateRegistry.Active
            .Concat(IssueStateRegistry.Resolved)
            .ToDictionary(name => name, _ => 0, StringComparer.Ordinal);

        foreach (StateCountRow row in rows)
        {
            // Skip discriminator values not in the registry — TryGetValue avoids a double lookup.
            if (counts.TryGetValue(row.State, out _))
            {
                counts[row.State] = row.Count;
            }
        }

        return new IssueStateCounts(counts);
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

    private sealed record StateCountRow(string State, int Count);
}
