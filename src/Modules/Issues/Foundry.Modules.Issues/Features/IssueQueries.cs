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
            .Select(i => IssueSummaryMapping.ToSummary(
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

        return IssueSummaryMapping.ToSummary(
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

    public async Task<Result<IssueDetail>> GetIssueDetailAsync(
        IssueId issueId,
        CancellationToken cancellationToken)
    {
        // Full entity load is required here — EF cannot translate the is-pattern discriminator
        // matching used in IssueStateDetailsMapping.BuildStateDetails into SQL, so projection is not feasible.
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

        string state = IssueSummaryMapping.GetStateDiscriminator(issue);

        TransientRetryDetails? transientRetry = await BuildTransientRetryDetailsAsync(issue, cancellationToken);
        IssueStateDetails? stateDetails = await WithCatchUpAsync(
            issue,
            IssueStateDetailsMapping.BuildStateDetails(issue, transientRetry),
            cancellationToken);
        stateDetails = await WithConflictWaitAsync(issue, stateDetails, cancellationToken);
        stateDetails = await WithReminderDueAsync(issue, stateDetails, cancellationToken);
        stateDetails = IssueStateDetailsMapping.WithLatestReview(issue, stateDetails);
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
            Kind: TriageDetailsMapping.BuildKindDetails(issue),
            Triage: TriageDetailsMapping.BuildTriageDetails(issue),
            Clarifications: ClarificationMapping.BuildClarificationDetails(issue),
            RunKind: IssueSummaryMapping.RunKindName(issue.RunKind),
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
            ChecksRunState.Queued => ChecksRunTokens.QueuedRun(run, await BuildChecksRunWaitAsync(run.Id, cancellationToken)),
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
                ChecksRunTokens.ResultToken(finished.Result),
                (finished.Result as ChecksRunResult.Failed)?.ExitCode,
                (finished.Result as ChecksRunResult.CouldNotRun)?.Fault is { } fault ? ChecksRunTokens.FaultToken(fault) : null,
                (int)Math.Round(finished.Duration.TotalSeconds),
                finished.LogTail,
                Wait: null),
            _ => throw new InvalidOperationException($"Unknown checks run state {run.State.GetType().Name}."),
        };
    }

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
                return new ChecksRunWaitDetails(ChecksRunTokens.WaitToken(wait), RepositorySlug: null, IssueNumber: null);
        }
    }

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
            RevertedFileRestoreTokens.BuildRestoreDetails(status));
    }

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
            .Select(i => IssueSummaryMapping.ToSummary(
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
