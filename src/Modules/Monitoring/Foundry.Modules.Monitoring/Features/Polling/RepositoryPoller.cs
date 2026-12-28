using System.Diagnostics;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Accounts.Tokens;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Features.PackageSources;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.PullRequestWatch;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using Watch = Foundry.Modules.Monitoring.Features.PullRequestWatch.PullRequestWatch;

namespace Foundry.Modules.Monitoring.Features.Polling;

internal sealed class RepositoryPoller(
    IIssuePollQueries issuePollQueries,
    DbContext dbContext,
    IDomainEventDispatcher domainEventDispatcher,
    IIntegrationEventDispatcher integrationEventDispatcher,
    IRepositoryEligibilityEvaluator eligibilityEvaluator,
    BranchRuleEnforcer branchRuleEnforcer,
    WebhookNudgeQueue nudgeQueue,
    PostedCommentRegistry postedCommentRegistry,
    IChecksRunQueries checksRunQueries,
    IChecksRunner checksRunner,
    ILogger<RepositoryPoller> logger)
{
    /// <summary>
    /// The fixed per-cycle provider call budget that does NOT scale with issue count:
    /// one eligibility branch-rules GET, one <see cref="IIssueProvider.ListRootDirectoryAsync"/> root listing (its
    /// root <c>nuget.config</c> is read only when its blob SHA changed, so that read is not part of the fixed cost)
    /// and one <see cref="IIssueProvider.GetIssuesAsync"/> listing call.
    /// This applies when the repository's write-probe verdict is Granted (the cheap eligibility path),
    /// there are zero review issues, zero dependency candidates, and zero checks-pending issues.
    /// Referenced by ADR 0066 and DOMAIN.md; asserted by the poll-call invariance test.
    /// </summary>
    internal const int MaxFixedPollCallsPerCycle = 3;

    /// <summary>
    /// Grace window for <c>NoneDetected</c> verdicts: the poller waits this long before treating
    /// absent checks as a gate decision. Checks are sometimes registered asynchronously after a
    /// PR opens, so a short grace window avoids premature resolution.
    /// </summary>
    internal static readonly TimeSpan ChecksNoneGraceWindow = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Maximum time the poller will wait for a <c>Pending</c> verdict to resolve.
    /// After this upper bound elapses the issue is advanced to review with outcome <c>Unfinished</c>.
    /// </summary>
    internal static readonly TimeSpan ChecksPendingUpperBound = TimeSpan.FromMinutes(60);

    public async Task<Result> PollAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        Result<PollChanges> result = await PollDetectingChangesAsync(repository, provider, now, cancellationToken);

        return result is Result<PollChanges>.Failure failure ? failure.Error : Result.Ok();
    }

    /// <summary>
    /// Runs one full scheduled poll — the composition of every per-pass entry point, in the same order
    /// and with the same saves a nudge would use (ADR 0085). Returns the categories of change found —
    /// candidate <em>missed changes</em>, filtered per provider by the caller: issue detection, detail
    /// change or untrack; a closed issue or pull request; new review feedback; a provider-driven checks
    /// verdict; or a branch-rule change. Time-based checks exits and dependency refreshes never count.
    /// </summary>
    internal async Task<Result<PollChanges>> PollDetectingChangesAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Root nuget.config first: the declared package sources, saved with the listing pass below. Read before
        // eligibility, so a newly declared source (Unchecked until the next probe) blocks dispatch in this poll.
        await RootNuGetConfigRefresh.RefreshAsync(repository, provider, logger, cancellationToken);

        // Pass 0: evaluate repository-level eligibility every poll cycle.
        RepositoryEligibility? eligibilityBefore = repository.Eligibility;
        await EvaluateEligibilityAsync(repository, now, cancellationToken);
        bool branchRulesChanged = BranchRuleOutcomeChanged(eligibilityBefore, repository.Eligibility);

        // Passes 1-2: listing (detect, detail change, complete-listing untrack), stamping the poll time.
        Result<bool> listingResult = await RunListingCoreAsync(
            repository,
            provider,
            now,
            markPolled: true,
            cancellationToken);

        if (listingResult is not Result<bool>.Success listingSuccess)
        {
            return listingResult is Result<bool>.Failure listingFailure
                ? Result<PollChanges>.Fail(listingFailure.Error)
                : Result<PollChanges>.Fail(new Error("Monitoring.UnexpectedResult", "The listing pass returned an unexpected result type."));
        }

        // Pass 3: detect dependencies for the dispatch-candidate issues the dependency handler can act on.
        await RunDependencyPassAsync(repository, provider, cancellationToken);

        // Pass 4: check provider-side status of all review issues.
        bool reviewChanged = await RunReviewPassAsync(repository, provider, issueNumber: null, cancellationToken);

        // Pass 5: check provider-side checks verdict for all checks-pending issues.
        bool checksChanged = await RunChecksPassAsync(repository, provider, issueNumber: null, now, cancellationToken);

        PollChanges changes = PollChanges.None;
        changes |= listingSuccess.Value ? PollChanges.IssueListing : PollChanges.None;
        changes |= reviewChanged ? PollChanges.Review : PollChanges.None;
        changes |= checksChanged ? PollChanges.Checks : PollChanges.None;
        changes |= branchRulesChanged ? PollChanges.BranchRules : PollChanges.None;
        return Result<PollChanges>.Ok(changes);
    }

    /// <summary>
    /// Whether the branch-rule outcome changed between two eligibility evaluations. Only outcomes decided
    /// by the default branch's rules compare (<c>Eligible</c>, or <c>Ineligible</c> with branch-rule
    /// violations only); a transition through <c>Unreachable</c>, a write-probe denial or a missing
    /// credential is not a branch-rule change.
    /// </summary>
    internal static bool BranchRuleOutcomeChanged(RepositoryEligibility? before, RepositoryEligibility? after)
    {
        HashSet<string>? beforeRules = BranchRuleViolations(before);
        HashSet<string>? afterRules = BranchRuleViolations(after);

        return beforeRules is not null && afterRules is not null && !beforeRules.SetEquals(afterRules);
    }

    private static HashSet<string>? BranchRuleViolations(RepositoryEligibility? eligibility)
    {
        switch (eligibility)
        {
            case RepositoryEligibility.Eligible:
                return [];
            case RepositoryEligibility.Ineligible ineligible:
                HashSet<string> rules = ineligible.Violations.Select(v => v.Rule).ToHashSet(StringComparer.Ordinal);
                return rules.All(IsBranchRule) ? rules : null;
            default:
                return null;
        }
    }

    private static bool IsBranchRule(string rule) =>
        rule == EligibilityViolation.AllowDirectPushesRule
        || rule == EligibilityViolation.AllowForcePushesRule
        || rule == EligibilityViolation.AllowDeletionRule;

    /// <summary>
    /// The branch-rules eligibility step on its own (nudged by <c>branch_protection_rule</c> and
    /// <c>repository_ruleset</c> deliveries): evaluates and persists the repository's eligibility.
    /// </summary>
    public async Task RunBranchRulesStepAsync(
        MonitoredRepository repository,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await EvaluateEligibilityAsync(repository, now, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        await domainEventDispatcher.DispatchRepositoryEventsAsync([repository], cancellationToken);
    }

    /// <summary>
    /// The listing pass on its own (nudged by <c>issues</c> deliveries): detection, detail change, and the
    /// complete-listing untrack guard and close check for issues whose run holds unpublished work. Unlike a
    /// scheduled poll it does not stamp <c>LastPolledAt</c>, so the scheduled cadence is unaffected. Returns
    /// whether a webhook-mapped change was found.
    /// </summary>
    public Task<Result<bool>> RunListingPassAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        DateTimeOffset now,
        CancellationToken cancellationToken)
        => RunListingCoreAsync(repository, provider, now, markPolled: false, cancellationToken);

    /// <summary>
    /// The dependency pass on its own: refreshes the blockers of every dispatch-candidate issue. Run after
    /// a listing pass on the same provider instance, the GitHub provider answers from the listing's cached
    /// dependency data without further calls.
    /// </summary>
    public async Task RunDependencyPassAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        CancellationToken cancellationToken)
    {
        // Re-query after the listing save so issues newly detected in this cycle are included.
        IReadOnlySet<int> candidateNumbers = await issuePollQueries.GetDispatchCandidateIssueNumbersAsync(
            repository.Id,
            cancellationToken);

        await DetectDependenciesAsync(repository, provider, candidateNumbers, cancellationToken);

        await integrationEventDispatcher.DispatchAsync(repository.IntegrationEvents, cancellationToken);
        repository.ClearIntegrationEvents();
        await dbContext.SaveChangesAsync(cancellationToken);
        await domainEventDispatcher.DispatchAsync(repository.DomainEvents, cancellationToken);
        repository.ClearDomainEvents();
    }

    /// <summary>
    /// The review pass — for every review issue, or only <paramref name="issueNumber"/> when supplied
    /// (nudged by pull request, review and PR comment deliveries). Returns whether a webhook-mapped
    /// change was found.
    /// </summary>
    public async Task<bool> RunReviewPassAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        int? issueNumber,
        CancellationToken cancellationToken)
    {
        bool changed = await DetectReviewStatusChangesAsync(repository, provider, issueNumber, cancellationToken);
        changed |= await DetectReviewStepClosuresAsync(repository, provider, issueNumber, cancellationToken);
        changed |= await DetectQueuedRevisionClosuresAsync(repository, provider, issueNumber, cancellationToken);

        await integrationEventDispatcher.DispatchAsync(repository.IntegrationEvents, cancellationToken);
        repository.ClearIntegrationEvents();
        await dbContext.SaveChangesAsync(cancellationToken);

        return changed;
    }

    /// <summary>
    /// The checks pass — for every checks-pending issue, or only <paramref name="issueNumber"/> when
    /// supplied (nudged by <c>check_suite</c>, <c>status</c> and deadline nudges). Returns whether a
    /// webhook-mapped change was found.
    /// </summary>
    public async Task<bool> RunChecksPassAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        int? issueNumber,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        bool changed = await DetectChecksPendingStatusChangesAsync(
            repository,
            provider,
            issueNumber,
            now,
            cancellationToken);

        await integrationEventDispatcher.DispatchAsync(repository.IntegrationEvents, cancellationToken);
        repository.ClearIntegrationEvents();
        await dbContext.SaveChangesAsync(cancellationToken);

        return changed;
    }

    private async Task EvaluateEligibilityAsync(
        MonitoredRepository repository,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Branch on whether a fresh write probe is due: a verdict checked against an older permission list
        // (any kind, Granted included, so a newly required permission is checked on the next poll), an
        // Unknown verdict never attempted or past its
        // 15-minute cooldown, or a Denied verdict with no probe time or past its one-hour cooldown (a
        // permission gained in place on the provider raises no credential event). Repositories with no
        // credential early-return Ineligible(NoCredential) inside both evaluation paths before any probe
        // is issued, so a credential-less repo whose verdict is due stays due at zero API cost.
        if (repository.IsDueForWriteProbe(now, TokenPermissions.CurrentVersions))
        {
            await eligibilityEvaluator.EvaluateFullyAndStoreAsync(repository, now, cancellationToken);
        }
        else
        {
            // Verdict is current: Granted, or Unknown or Denied within its cooldown — use the cheap path.
            await eligibilityEvaluator.EvaluateBranchRulesAndStoreAsync(repository, cancellationToken);
        }

        // The poll's one branch-rules write (ADR 0084): only when owed because the plan started offering rules.
        await branchRuleEnforcer.WriteOwedRulesAsync(repository, now, cancellationToken);
    }

    private async Task<Result<bool>> RunListingCoreAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        DateTimeOffset now,
        bool markPolled,
        CancellationToken cancellationToken)
    {
        IReadOnlySet<int> knownNumbers = await issuePollQueries.GetKnownIssueNumbersAsync(
            repository.Id,
            cancellationToken);

        Result<IssueListing> providerResult = await provider.GetIssuesAsync(
            repository.Slug,
            cancellationToken);

        if (providerResult is not Result<IssueListing>.Success providerSuccess)
        {
            if (providerResult is Result<IssueListing>.Failure f)
            {
                return Result<bool>.Fail(f.Error);
            }

            return Result<bool>.Fail(new Error("Monitoring.UnexpectedResult", "GetIssues returned an unexpected result type."));
        }

        IssueListing listing = providerSuccess.Value;
        IReadOnlyList<ProviderIssue> fetchedIssues = listing.Issues;

        HashSet<int> fetchedNumbers = fetchedIssues
            .Select(i => i.Number)
            .ToHashSet();

        bool detected = DetectNewIssues(repository, fetchedIssues, knownNumbers, now);
        bool detailsChanged = await DetectDetailChangesAsync(repository, fetchedIssues, knownNumbers, cancellationToken);
        bool untracked = false;
        bool closed = false;

        // Only run the untrack pass when the listing is provably complete. An incomplete listing
        // (IsComplete: false, pagination cap reached) cannot distinguish a missing issue from one
        // that simply fell outside the fetched window, so skipping keeps the poll returning success
        // while detection, detail-change, dependency, and review passes all continue normally.
        if (listing.IsComplete)
        {
            // A previously-suppressed repo has recovered — clear suppression before the untrack pass.
            repository.ClearUntrackSuppression();

            IReadOnlySet<int> untrackableNumbers = await issuePollQueries.GetUntrackableIssueNumbersAsync(
                repository.Id,
                cancellationToken);

            untracked = DetectUntrackedIssues(repository, untrackableNumbers, fetchedNumbers);

            // Absence alone cannot tell a closed issue from a removed trigger label, so a missing issue whose run
            // holds unpublished work asks the provider; it completes only when the issue is closed.
            IReadOnlySet<int> unpublishedRunNumbers = await issuePollQueries.GetUnpublishedRunIssueNumbersAsync(
                repository.Id,
                cancellationToken);

            closed = await DetectClosedUnpublishedRunIssuesAsync(
                repository,
                provider,
                unpublishedRunNumbers,
                fetchedNumbers,
                cancellationToken);
        }
        else
        {
            // Log a warning only on the first transition into suppression (null→set).
            // Subsequent incomplete polls are steady-state suppressed and log nothing (AC4).
            bool justSuppressed = repository.SuppressUntracking(now);
            if (justSuppressed)
            {
                logger.LogWarning(
                    "Untrack pass suppressed for repository {Slug}: listing is incomplete. " +
                    "Suppressed since {SuppressedAt}.",
                    repository.Slug,
                    now);
            }
        }

        if (markPolled)
        {
            repository.MarkPolled(now);
        }

        await integrationEventDispatcher.DispatchAsync(repository.IntegrationEvents, cancellationToken);
        repository.ClearIntegrationEvents();
        await dbContext.SaveChangesAsync(cancellationToken);
        await domainEventDispatcher.DispatchAsync(repository.DomainEvents, cancellationToken);
        repository.ClearDomainEvents();

        return Result<bool>.Ok(detected || detailsChanged || untracked || closed);
    }

    private static async Task<bool> DetectClosedUnpublishedRunIssuesAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        IReadOnlySet<int> unpublishedRunNumbers,
        HashSet<int> fetchedNumbers,
        CancellationToken cancellationToken)
    {
        bool closed = false;

        foreach (int issueNumber in unpublishedRunNumbers)
        {
            if (fetchedNumbers.Contains(issueNumber))
            {
                continue;
            }

            Result<bool> isClosedResult = await provider.IsIssueClosedAsync(
                repository.Slug,
                issueNumber,
                cancellationToken);

            // A failed check records nothing; the next complete listing pass asks again.
            if (isClosedResult is Result<bool>.Success { Value: true })
            {
                repository.RecordIntegrationEvent(new ProviderIssueClosed(repository.Id, issueNumber, PullRequestMerged: false));
                closed = true;
            }
        }

        return closed;
    }

    private static async Task DetectDependenciesAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        IReadOnlySet<int> issueNumbers,
        CancellationToken cancellationToken)
    {
        // HTTP calls are sequential: GitHub has no batch dependencies endpoint,
        // and issue counts per repository are expected to be small (design decision D6).
        foreach (int issueNumber in issueNumbers)
        {
            Result<IReadOnlyList<int>> dependencyResult = await provider.GetDependenciesAsync(
                repository.Slug,
                issueNumber,
                cancellationToken);

            if (dependencyResult is not Result<IReadOnlyList<int>>.Success dependencySuccess)
            {
                continue;
            }

            repository.RecordIntegrationEvent(new IssueDependenciesDetected(
                repository.Id,
                issueNumber,
                dependencySuccess.Value));
        }
    }

    private static bool DetectNewIssues(
        MonitoredRepository repository,
        IReadOnlyList<ProviderIssue> fetchedIssues,
        IReadOnlySet<int> knownNumbers,
        DateTimeOffset now)
    {
        bool detected = false;

        foreach (ProviderIssue issue in fetchedIssues)
        {
            if (!knownNumbers.Contains(issue.Number))
            {
                repository.RecordIntegrationEvent(new IssueDetected(
                    repository.Id,
                    issue.Number,
                    issue.Title,
                    issue.Author,
                    issue.Url,
                    issue.Labels,
                    issue.IssueKindLabel,
                    now));
                detected = true;
            }
        }

        return detected;
    }

    private async Task<bool> DetectDetailChangesAsync(
        MonitoredRepository repository,
        IReadOnlyList<ProviderIssue> fetchedIssues,
        IReadOnlySet<int> knownNumbers,
        CancellationToken cancellationToken)
    {
        HashSet<int> knownFetchedNumbers = knownNumbers
            .Where(n => fetchedIssues.Any(i => i.Number == n))
            .ToHashSet();

        if (knownFetchedNumbers.Count == 0)
        {
            return false;
        }

        IReadOnlyDictionary<int, IssueSnapshot> snapshots = await issuePollQueries.GetIssueSnapshotsAsync(
            repository.Id,
            knownFetchedNumbers,
            cancellationToken);

        bool changed = false;

        foreach (ProviderIssue issue in fetchedIssues)
        {
            if (!snapshots.TryGetValue(issue.Number, out IssueSnapshot? snapshot))
            {
                continue;
            }

            if (HasDetailsChanged(snapshot, issue))
            {
                repository.RecordIntegrationEvent(new IssueDetailsChanged(
                    repository.Id,
                    issue.Number,
                    issue.Title,
                    issue.Labels,
                    issue.IssueKindLabel));
                changed = true;
            }
        }

        return changed;
    }

    private async Task<bool> DetectReviewStatusChangesAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        int? issueNumber,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ReviewIssueInfo> reviewIssues = await issuePollQueries.GetReviewIssuesAsync(
            repository.Id,
            cancellationToken);

        PostedCommentIds postedComments = reviewIssues.Count > 0
            ? await postedCommentRegistry.LoadAsync(repository.Id, cancellationToken)
            : PostedCommentIds.None;

        bool changed = false;

        // HTTP calls are sequential: GitHub has no batch issue/PR status endpoint,
        // and review issues per repository are expected to be small (design decision D6).
        foreach (ReviewIssueInfo reviewIssue in reviewIssues)
        {
            if (issueNumber is { } targetNumber && reviewIssue.IssueNumber != targetNumber)
            {
                continue;
            }

            Result<PullRequestWayOut> wayOutResult = await Watch.ReadAsync(
                provider,
                repository.Slug,
                reviewIssue.IssueNumber,
                reviewIssue.PullRequestUrl,
                cancellationToken);

            if (RecordClosure(repository, reviewIssue.IssueNumber, wayOutResult))
            {
                changed = true;
                continue;
            }

            if (wayOutResult is not Result<PullRequestWayOut>.Success { Value: PullRequestWayOut.Open open })
            {
                continue;
            }

            await ReconcileMarkedReadyAsync(repository, provider, reviewIssue, open, cancellationToken);

            Result<ReviewFeedback> feedbackResult = await provider.GetReviewFeedbackAsync(
                repository.Slug,
                reviewIssue.PullRequestUrl,
                reviewIssue.FeedbackCutoffAt,
                postedComments,
                cancellationToken);

            if (feedbackResult is not Result<ReviewFeedback>.Success feedbackSuccess)
            {
                continue;
            }

            if (feedbackSuccess.Value.HeldBackUntil is { } heldBackUntil)
            {
                // Comments still inside the quiet period would otherwise wait for the backstop poll:
                // re-run this issue's review pass once the newest of them becomes actionable (issue #702).
                // Same-key nudges coalesce, so a burst of held comments yields one follow-up run.
                nudgeQueue.TryEnqueue(new Nudge(
                    new NudgeKey(repository.Id, NudgePass.Review, reviewIssue.IssueNumber),
                    heldBackUntil));
            }

            if (feedbackSuccess.Value.Comments.Count > 0)
            {
                ReviewFeedback feedback = feedbackSuccess.Value;
                repository.RecordIntegrationEvent(new PullRequestChangesRequested(
                    repository.Id,
                    reviewIssue.IssueNumber,
                    feedback.Comments,
                    feedback.OmittedCommentCount,
                    feedback.NewestCommentAt));
                changed = true;
            }
            else if (feedbackSuccess.Value.HeldBackUntil is null
                && HasHeadMoved(reviewIssue.VerifiedHeadSha, open.Head))
            {
                // Checked only after feedback: a fix run moves the feedback cutoff to its own start, so a comment
                // posted with a push must be acted on first; that revision's own path re-checks the new head.
                repository.RecordIntegrationEvent(
                    new ProviderPullRequestHeadMoved(repository.Id, reviewIssue.IssueNumber));
                changed = true;
            }
            else if (feedbackSuccess.Value.HeldBackUntil is null
                && !reviewIssue.ChecksPassed
                && await HaveChecksPassedOnRerunAsync(provider, repository, reviewIssue.PullRequestUrl, open.Head, cancellationToken))
            {
                // A rerun of the same commits can turn a non-passed verdict green (ADR 0108). Only green counts:
                // the gate confirms and routes it, and a red rerun on unchanged code starts no fix run.
                repository.RecordIntegrationEvent(
                    new ProviderPullRequestChecksPassed(repository.Id, reviewIssue.IssueNumber));

                // No provider delivery announces a Foundry Checks Run's verdict, so it is no missed webhook change.
                changed |= !repository.BranchRulesUnavailableOnPlan;
            }
        }

        return changed;
    }

    /// <summary>
    /// Marks a review issue's draft pull request ready for review, once: the issue reaching review ends Foundry's
    /// checks-fix and review-fix cycle. A pull request already found ready (a person marked it, or it opened before
    /// drafts) is recorded without a provider call. Once recorded, the pull request is never touched again, so a
    /// person's re-draft stands. A failed call records nothing, so the next pass retries.
    /// </summary>
    private async Task ReconcileMarkedReadyAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        ReviewIssueInfo reviewIssue,
        PullRequestWayOut.Open open,
        CancellationToken cancellationToken)
    {
        if (reviewIssue.IsPullRequestMarkedReady)
        {
            return;
        }

        if (open.IsDraft)
        {
            Result marked = await provider.MarkPullRequestReadyAsync(
                repository.Slug,
                reviewIssue.PullRequestUrl,
                cancellationToken);

            if (marked is Result.Failure failure)
            {
                logger.LogWarning(
                    "Marking the pull request of issue #{IssueNumber} in '{Slug}' ready for review failed; the next poll retries: {Error}",
                    reviewIssue.IssueNumber,
                    repository.Slug,
                    failure.Error.Message);
                return;
            }
        }

        repository.RecordIntegrationEvent(
            new PullRequestMarkedReady(repository.Id, reviewIssue.IssueNumber, reviewIssue.PullRequestUrl));
    }

    /// <summary>
    /// For every issue in the review step (ADR 0113), or only <paramref name="issueNumber"/> when supplied: records a
    /// closed issue (a person merged the pull request with a closing keyword) or a pull request closed without merging.
    /// The reviewer's verdict, not the provider, moves such an issue on otherwise, so feedback and heads are not read.
    /// </summary>
    private async Task<bool> DetectReviewStepClosuresAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        int? issueNumber,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ReviewStepIssueInfo> reviewStepIssues = await issuePollQueries.GetReviewStepIssuesAsync(
            repository.Id,
            cancellationToken);

        bool changed = false;

        foreach (ReviewStepIssueInfo reviewStepIssue in reviewStepIssues)
        {
            if (issueNumber is { } targetNumber && reviewStepIssue.IssueNumber != targetNumber)
            {
                continue;
            }

            Result<PullRequestWayOut> wayOutResult = await Watch.ReadAsync(
                provider,
                repository.Slug,
                reviewStepIssue.IssueNumber,
                reviewStepIssue.PullRequestUrl,
                cancellationToken);

            changed |= RecordClosure(repository, reviewStepIssue.IssueNumber, wayOutResult);
        }

        return changed;
    }

    /// <summary>
    /// For every revision queued or held by open blockers, or only <paramref name="issueNumber"/> when supplied: records a
    /// pull request closed without merging, which fails the revision before it starts. The issue's own closure is left to
    /// the listing's close path, which untracks these resting states.
    /// </summary>
    private async Task<bool> DetectQueuedRevisionClosuresAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        int? issueNumber,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<QueuedRevisionIssueInfo> queuedRevisions = await issuePollQueries.GetQueuedRevisionIssuesAsync(
            repository.Id,
            cancellationToken);

        bool changed = false;

        foreach (QueuedRevisionIssueInfo queuedRevision in queuedRevisions)
        {
            if (issueNumber is { } targetNumber && queuedRevision.IssueNumber != targetNumber)
            {
                continue;
            }

            Result<PullRequestState> stateResult = await provider.GetPullRequestStateAsync(
                repository.Slug,
                queuedRevision.PullRequestUrl,
                cancellationToken);

            if (stateResult is Result<PullRequestState>.Success { Value: PullRequestState.Closed })
            {
                repository.RecordIntegrationEvent(
                    new ProviderPullRequestClosed(repository.Id, queuedRevision.IssueNumber));
                changed = true;
            }
        }

        return changed;
    }

    private async Task<bool> DetectChecksPendingStatusChangesAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        int? issueNumber,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ChecksPendingIssueInfo> checksPendingIssues = await issuePollQueries.GetChecksPendingIssuesAsync(
            repository.Id,
            cancellationToken);

        bool changed = false;

        // HTTP calls are sequential: GitHub has no batch issue/PR status endpoint,
        // and checks-pending issues per repository are expected to be small (design decision D6).
        foreach (ChecksPendingIssueInfo checksPendingIssue in checksPendingIssues)
        {
            if (issueNumber is { } targetNumber && checksPendingIssue.IssueNumber != targetNumber)
            {
                continue;
            }

            Result<PullRequestWayOut> wayOutResult = await Watch.ReadAsync(
                provider,
                repository.Slug,
                checksPendingIssue.IssueNumber,
                checksPendingIssue.PullRequestUrl,
                cancellationToken);

            if (RecordClosure(repository, checksPendingIssue.IssueNumber, wayOutResult))
            {
                changed = true;
                continue;
            }

            // A merged pull request raises nothing here: the issue completes on a later poll when the provider issue
            // closes. A failed read is retried on the next poll.
            if (wayOutResult is not Result<PullRequestWayOut>.Success { Value: PullRequestWayOut.Open open })
            {
                continue;
            }

            // Read at each pass, so a plan or visibility change takes effect on the next poll (ADR 0146).
            if (repository.BranchRulesUnavailableOnPlan)
            {
                await ResolveFoundryChecksAsync(repository, checksPendingIssue, open, now, cancellationToken);
                continue;
            }

            // PR is still open — read the checks verdict and apply the gate decision.
            Result<Checks> checksResult = await provider.GetChecksAsync(
                repository.Slug,
                checksPendingIssue.PullRequestUrl,
                cancellationToken);

            if (checksResult is not Result<Checks>.Success checksSuccess)
            {
                continue;
            }

            TimeSpan elapsed = now - checksPendingIssue.EnteredChecksPendingAt;

            if (checksPendingIssue.ChecksRetriedAt is not null)
            {
                if (checksSuccess.Value is Checks.Pending)
                {
                    repository.RecordIntegrationEvent(
                        new ChecksRetryRestarted(repository.Id, checksPendingIssue.IssueNumber));
                }
                else if (checksSuccess.Value is Checks.Red
                    && now - checksPendingIssue.ChecksRetriedAt.Value < ChecksNoneGraceWindow)
                {
                    // Until the checks read pending after the retry, a red read may still be the verdict the retry
                    // answered rather than the retried jobs' own. Past the grace window it is taken as theirs, so a job
                    // that failed again between two reads does not hold a real failure for the gate's upper bound.
                    continue;
                }
            }

            string? outcome = ResolveChecksOutcome(checksSuccess.Value, elapsed);
            if (outcome is null)
            {
                // Issue stays in checks_pending — no event recorded this cycle.
                continue;
            }

            string headSha = open.Head.Value;
            if (checksSuccess.Value is Checks.Red { IsInfrastructureFailure: false } owedRed
                && string.Equals(checksPendingIssue.OwedChecksRetryHeadSha, headSha, StringComparison.Ordinal))
            {
                if (await RetryFailingJobsAsync(
                    provider,
                    repository.Slug,
                    owedRed.FailingChecks,
                    allowInfrastructureFailures: false,
                    cancellationToken))
                {
                    repository.RecordIntegrationEvent(
                        new ChecksRetried(repository.Id, checksPendingIssue.IssueNumber, headSha, now));
                    changed = true;
                    continue;
                }

                logger.LogInformation(
                    "The failing CI jobs of repository {RepositoryId} issue {IssueNumber} could not all be retried; its red verdict goes to review.",
                    repository.Id,
                    checksPendingIssue.IssueNumber);
            }

            // A runner fault (a cancelled or never-started job) says nothing about the code, so it earns one retry per head
            // before a person is asked to rerun it.
            if (checksSuccess.Value is Checks.Red { IsInfrastructureFailure: true } infrastructureRed
                && !string.Equals(checksPendingIssue.InfrastructureChecksRetryHeadSha, headSha, StringComparison.Ordinal))
            {
                if (await RetryFailingJobsAsync(
                    provider,
                    repository.Slug,
                    infrastructureRed.FailingChecks,
                    allowInfrastructureFailures: true,
                    cancellationToken))
                {
                    repository.RecordIntegrationEvent(
                        new ChecksInfrastructureRetried(repository.Id, checksPendingIssue.IssueNumber, headSha, now));
                    changed = true;
                    continue;
                }

                logger.LogInformation(
                    "The infrastructure-failed CI jobs of repository {RepositoryId} issue {IssueNumber} could not all be retried; its red verdict goes to review.",
                    repository.Id,
                    checksPendingIssue.IssueNumber);
            }

            // A flaky test or a registry error passes on a rerun, which costs far less than a fix run, so a red verdict
            // within the fix budget reruns its failing jobs once per head first. The owed retry already answers a
            // head a fix run found nothing to change on.
            if (checksSuccess.Value is Checks.Red { IsInfrastructureFailure: false } fixableRed
                && fixableRed.FailingChecks.Any(check => !check.IsInfrastructureFailure)
                && !checksPendingIssue.ChecksFixBudgetSpent
                && !string.Equals(checksPendingIssue.OwedChecksRetryHeadSha, headSha, StringComparison.Ordinal)
                && !string.Equals(checksPendingIssue.FixChecksRetryHeadSha, headSha, StringComparison.Ordinal))
            {
                BeforeFixRerun rerun = await RerunFailingJobsBeforeFixAsync(
                    provider,
                    repository.Slug,
                    fixableRed.FailingChecks,
                    cancellationToken);
                if (rerun is BeforeFixRerun.Issued)
                {
                    repository.RecordIntegrationEvent(
                        new ChecksRetriedBeforeFix(repository.Id, checksPendingIssue.IssueNumber, headSha, now));
                    changed = true;
                    continue;
                }

                logger.LogInformation(
                    "The failing CI jobs of repository {RepositoryId} issue {IssueNumber} were not rerun before a fix ({Reason}); its red verdict starts a fix run.",
                    repository.Id,
                    checksPendingIssue.IssueNumber,
                    rerun);
            }

            IReadOnlyList<FailingCheck> failingChecks = checksSuccess.Value is Checks.Red red
                ? red.FailingChecks
                : [];

            repository.RecordIntegrationEvent(new ChecksVerdictResolved(
                repository.Id,
                checksPendingIssue.IssueNumber,
                outcome,
                failingChecks,
                headSha,
                repository.MergeWhenChecksPass,
                repository.ReviewPullRequests));

            // Only a provider-driven verdict counts as a webhook-mapped change; the grace-window and
            // upper-bound exits are time-based (deadline nudges), never announced by a delivery.
            if (IsProviderDrivenVerdict(checksSuccess.Value))
            {
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// Gates a checks-pending issue of a repository whose plan offers no branch rules on Foundry's own Checks Run of the
    /// pull request's head (ADR 0146); the provider's checks are never read. A head without a run gets one requested. A
    /// queued or running run keeps the issue waiting with no upper bound, since the run ends by its own deadline. No
    /// provider delivery announces a run's verdict, so none counts as a missed webhook change.
    /// </summary>
    private async Task ResolveFoundryChecksAsync(
        MonitoredRepository repository,
        ChecksPendingIssueInfo checksPendingIssue,
        PullRequestWayOut.Open open,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        string headSha = open.Head.Value;
        ChecksRunSnapshot? run = await checksRunQueries.FindAsync(repository.Id, headSha, cancellationToken);

        if (run is null)
        {
            await RequestChecksRunAsync(repository, checksPendingIssue, headSha, now, cancellationToken);
            return;
        }

        if (run.State is not ChecksRunState.Finished finished)
        {
            return;
        }

        (string outcome, IReadOnlyList<FailingCheck> failingChecks) = FoundryChecksVerdict(finished.Result);

        repository.RecordIntegrationEvent(new ChecksVerdictResolved(
            repository.Id,
            checksPendingIssue.IssueNumber,
            outcome,
            failingChecks,
            headSha,
            repository.MergeWhenChecksPass,
            repository.ReviewPullRequests));
    }

    /// <summary>
    /// Requests the Checks Run of <paramref name="headSha"/>. A branch the runner refuses can never be checked, so once
    /// the upper bound has passed the issue leaves the gate <c>unfinished</c> for a person rather than wait forever.
    /// </summary>
    private async Task RequestChecksRunAsync(
        MonitoredRepository repository,
        ChecksPendingIssueInfo checksPendingIssue,
        string headSha,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        try
        {
            await checksRunner.RequestAsync(
                repository.Id,
                checksPendingIssue.IssueNumber,
                checksPendingIssue.BranchName,
                headSha,
                cancellationToken);
        }
        catch (ArgumentException ex)
        {
            logger.LogWarning(
                ex,
                "Foundry cannot run the checks of repository {RepositoryId} issue {IssueNumber} on branch {BranchName}.",
                repository.Id,
                checksPendingIssue.IssueNumber,
                checksPendingIssue.BranchName);

            if (now - checksPendingIssue.EnteredChecksPendingAt >= ChecksPendingUpperBound)
            {
                repository.RecordIntegrationEvent(new ChecksVerdictResolved(
                    repository.Id,
                    checksPendingIssue.IssueNumber,
                    "unfinished",
                    [],
                    headSha,
                    repository.MergeWhenChecksPass,
                    repository.ReviewPullRequests));
            }
        }
    }

    /// <summary>
    /// Maps a finished Checks Run to a <see cref="ChecksVerdictResolved"/> outcome. A missing Checks Script resolves
    /// <c>none_detected</c> at once: unlike CI, no check can still register later.
    /// </summary>
    private static (string Outcome, IReadOnlyList<FailingCheck> FailingChecks) FoundryChecksVerdict(ChecksRunResult result) =>
        result switch
        {
            ChecksRunResult.Passed => ("passed", []),
            ChecksRunResult.Failed => ("still_failing", [new FailingCheck(ChecksScript.Path, "failure", null)]),
            ChecksRunResult.CouldNotRun => (
                "infrastructure_failed",
                [new FailingCheck(ChecksScript.Path, "could_not_run", null, IsInfrastructureFailure: true)]),
            ChecksRunResult.NoChecksScript => ("none_detected", []),
            _ => throw new UnreachableException($"Unhandled checks run result: {result.GetType().Name}"),
        };

    /// <summary>
    /// The checks verdict no longer describes the pull request when the provider reports a head other than the
    /// stored one, or when none was stored (rows that predate the Verified Head).
    /// </summary>
    private static bool HasHeadMoved(string? verifiedHeadSha, CommitSha currentHead) =>
        !string.Equals(currentHead.Value, verifiedHeadSha, StringComparison.Ordinal);

    /// <summary>
    /// Records the event of a way out that ends the issue's current step: a closed provider issue, or a pull request
    /// closed without merging. Returns whether one was recorded.
    /// </summary>
    private static bool RecordClosure(
        MonitoredRepository repository,
        int issueNumber,
        Result<PullRequestWayOut> wayOutResult)
    {
        IIntegrationEvent? closure = wayOutResult switch
        {
            Result<PullRequestWayOut>.Success { Value: PullRequestWayOut.IssueClosed closed } =>
                new ProviderIssueClosed(repository.Id, issueNumber, closed.PullRequestMerged),
            Result<PullRequestWayOut>.Success { Value: PullRequestWayOut.PullRequestClosed } =>
                new ProviderPullRequestClosed(repository.Id, issueNumber),
            _ => null,
        };

        if (closure is null)
        {
            return false;
        }

        repository.RecordIntegrationEvent(closure);
        return true;
    }

    /// <summary>
    /// Reads a review issue's checks on its unchanged head: Foundry's own Checks Run of the head when the repository's
    /// plan offers no branch rules (ADR 0146), the provider's checks otherwise. A failed read counts as not green: the
    /// next pass asks again.
    /// </summary>
    private async Task<bool> HaveChecksPassedOnRerunAsync(
        IIssueProvider provider,
        MonitoredRepository repository,
        string pullRequestUrl,
        CommitSha head,
        CancellationToken cancellationToken)
    {
        if (repository.BranchRulesUnavailableOnPlan)
        {
            ChecksRunSnapshot? run = await checksRunQueries.FindAsync(repository.Id, head.Value, cancellationToken);
            return run?.State is ChecksRunState.Finished { Result: ChecksRunResult.Passed };
        }

        Result<Checks> checksResult = await provider.GetChecksAsync(repository.Slug, pullRequestUrl, cancellationToken);
        return checksResult is Result<Checks>.Success { Value: Checks.Green };
    }

    /// <summary>
    /// Retries every failing check's CI job, and answers whether all of them were retried. A check left red (a script
    /// that never ran, a check that is no CI job, a refused retry) keeps the retried verdict red, so a retry is only
    /// worth its CI time when every check can be retried; each check is resolved before any job is retried. An
    /// infrastructure failure is refused unless <paramref name="allowInfrastructureFailures"/> is set: the owed retry
    /// answers a fix run that found nothing to push, which a runner fault does not explain.
    /// </summary>
    private async Task<bool> RetryFailingJobsAsync(
        IIssueProvider provider,
        RepositorySlug slug,
        IReadOnlyList<FailingCheck> failingChecks,
        bool allowInfrastructureFailures,
        CancellationToken cancellationToken)
    {
        if (failingChecks.Count == 0
            || (!allowInfrastructureFailures && failingChecks.Any(check => check.IsInfrastructureFailure)))
        {
            return false;
        }

        IReadOnlyList<long>? jobIds = await ResolveCiJobIdsAsync(provider, slug, failingChecks, cancellationToken);
        if (jobIds is null)
        {
            return false;
        }

        foreach (long jobId in jobIds)
        {
            if (!await RetryCiJobAsync(provider, slug, jobId, cancellationToken))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Reruns every failing check's CI job, infrastructure failures included, before a fix run. Each check is resolved
    /// before any job is rerun, so a check that is no CI job reruns nothing. Unlike the owed and infrastructure retries,
    /// the rerun counts as issued once any job was rerun: its verdict is read either way, and a job left red only
    /// starts the fix run that would have started anyway.
    /// </summary>
    private async Task<BeforeFixRerun> RerunFailingJobsBeforeFixAsync(
        IIssueProvider provider,
        RepositorySlug slug,
        IReadOnlyList<FailingCheck> failingChecks,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<long>? jobIds = await ResolveCiJobIdsAsync(provider, slug, failingChecks, cancellationToken);
        if (jobIds is null)
        {
            return BeforeFixRerun.NotACiJob;
        }

        bool anyIssued = false;
        foreach (long jobId in jobIds)
        {
            anyIssued |= await RetryCiJobAsync(provider, slug, jobId, cancellationToken);
        }

        return anyIssued ? BeforeFixRerun.Issued : BeforeFixRerun.AllRefused;
    }

    /// <summary>
    /// Resolves every failing check to its CI job, or answers <see langword="null"/> when one is no CI job Foundry can
    /// retry.
    /// </summary>
    private async Task<IReadOnlyList<long>?> ResolveCiJobIdsAsync(
        IIssueProvider provider,
        RepositorySlug slug,
        IReadOnlyList<FailingCheck> failingChecks,
        CancellationToken cancellationToken)
    {
        List<long> jobIds = [];
        foreach (FailingCheck check in failingChecks)
        {
            Result<CiJobLookup> lookup = await provider.ResolveCiJobAsync(slug, check, cancellationToken);
            if (lookup is not Result<CiJobLookup>.Success { Value: CiJobLookup.Found found })
            {
                logger.LogInformation(
                    "Failing check {CheckName} in {Repository} is not a CI job Foundry can retry.",
                    check.Name,
                    slug.FullPath);
                return null;
            }

            jobIds.Add(found.JobId);
        }

        return jobIds;
    }

    private async Task<bool> RetryCiJobAsync(
        IIssueProvider provider,
        RepositorySlug slug,
        long jobId,
        CancellationToken cancellationToken)
    {
        Result retry = await provider.RetryCiJobAsync(slug, jobId, cancellationToken);
        if (retry is Result.Failure failure)
        {
            logger.LogWarning(
                "Retrying CI job {JobId} in {Repository} failed: {ErrorCode}.",
                jobId,
                slug.FullPath,
                failure.Error.Code);
            return false;
        }

        return true;
    }

    private enum BeforeFixRerun
    {
        Issued,
        NotACiJob,
        AllRefused,
    }

    private static bool IsProviderDrivenVerdict(Checks verdict) =>
        verdict is Checks.Green or Checks.Red or Checks.Unfinished;

    /// <summary>
    /// Maps a <see cref="Checks"/> verdict and elapsed time to a <see cref="ChecksVerdictResolved"/>
    /// outcome discriminator, or <c>null</c> when the issue should remain in <c>checks_pending</c>.
    /// </summary>
    private static string? ResolveChecksOutcome(Checks verdict, TimeSpan elapsed) =>
        verdict switch
        {
            Checks.Green => "passed",
            Checks.Red { IsInfrastructureFailure: true } => "infrastructure_failed",
            Checks.Red => "still_failing",
            Checks.Unfinished => "unfinished",
            Checks.Unreadable => "unreadable",
            Checks.NoneDetected when elapsed >= ChecksNoneGraceWindow => "none_detected",
            Checks.NoneDetected => null,
            Checks.Pending when elapsed >= ChecksPendingUpperBound => "unfinished",
            Checks.Pending => null,
            // Checks has a private constructor — all variants are enumerated above.
            // This arm is unreachable; throwing ensures a future variant is never silently ignored.
            _ => throw new UnreachableException($"Unhandled Checks variant: {verdict.GetType().Name}"),
        };

    private static bool DetectUntrackedIssues(
        MonitoredRepository repository,
        IReadOnlySet<int> untrackableNumbers,
        HashSet<int> fetchedNumbers)
    {
        bool untracked = false;

        foreach (int issueNumber in untrackableNumbers)
        {
            if (!fetchedNumbers.Contains(issueNumber))
            {
                repository.RecordIntegrationEvent(new ProviderIssueUntracked(repository.Id, issueNumber));
                untracked = true;
            }
        }

        return untracked;
    }

    private static bool HasDetailsChanged(IssueSnapshot snapshot, ProviderIssue issue)
    {
        if (snapshot.Title != issue.Title)
        {
            return true;
        }

        return !snapshot.Labels.ToHashSet().SetEquals(issue.Labels);
    }
}
