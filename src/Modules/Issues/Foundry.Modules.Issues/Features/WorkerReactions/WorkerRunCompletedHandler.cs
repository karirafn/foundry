using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Infrastructure;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Issues.Features.WorkerReactions;

[IntegrationEventHandlerIdentity("Issues.WorkerRunCompleted")]
internal sealed class WorkerRunCompletedHandler(
    DbContext db,
    IDomainEventDispatcher domainEventDispatcher,
    TimeProvider timeProvider,
    ILogger<WorkerRunCompletedHandler> logger) : IIntegrationEventHandler<WorkerRunCompleted>
{
    public async Task HandleAsync(WorkerRunCompleted @event, CancellationToken cancellationToken)
    {
        IssueId issueId = IssueId.From(@event.IssueId);
        DateTimeOffset now = timeProvider.GetUtcNow();

        Issue? issue = await db.Set<Issue>()
            .FirstOrDefaultAsync(i => i.Id == issueId, cancellationToken);

        if (issue is InProgressIssue inProgress)
        {
            if (@event.WorkerRunId != inProgress.WorkerRunId)
            {
                logger.LogWarning(
                    "WorkerRunCompleted for issue {IssueId} has run id {EventRunId} which does not match current run id {CurrentRunId}; ignoring stale event.",
                    @event.IssueId,
                    @event.WorkerRunId,
                    inProgress.WorkerRunId);
                return;
            }

            inProgress.RecordGateRevertedPaths(@event.Publish?.RevertedPaths ?? []);

            // The run's work is on a side branch, not the issue branch, so nothing the run did can move the issue on
            // until a person brings it into the issue branch (ADR 0100); divergence wins over the verdict and the merge state.
            // An event recorded before the reason was kept carries none: its branch moved (ADR 0101).
            if (@event.Publish?.DivergedSideBranch is { } sideBranchName)
            {
                if (@event.BranchName is null)
                {
                    logger.LogError(
                        "WorkerRunCompleted for issue {IssueId} reports a diverged side branch but no BranchName; skipping transition.",
                        @event.IssueId);
                    return;
                }

                BranchDivergedIssue diverged = inProgress.MarkBranchDiverged(
                    @event.BranchName,
                    sideBranchName,
                    @event.Publish.DivergenceReason ?? BranchDivergenceReason.BranchMoved,
                    @event.Publish.PullRequestUrl
                        ?? (@event.MergeState == WorkerRunMergeState.Open ? @event.PullRequestUrl : null),
                    now);
                await db.TransitionAsync(inProgress, diverged, TransitionOrigin.Run(@event.WorkerRunId), domainEventDispatcher, cancellationToken);
                return;
            }

            // A run that stopped to ask a person waits for input; a merged pull request never carries a request, since
            // the run's outcome resolved it as complete first (ADR 0096).
            if (@event.InputRequest is { } inputRequest && @event.MergeState != WorkerRunMergeState.Merged)
            {
                if (@event.BranchName is null)
                {
                    logger.LogError(
                        "WorkerRunCompleted for issue {IssueId} carries an input request but no BranchName; skipping transition.",
                        @event.IssueId);
                    return;
                }

                AwaitingInputIssue awaiting = inProgress.MarkAwaitingInput(
                    @event.BranchName,
                    @event.MergeState == WorkerRunMergeState.Open ? @event.PullRequestUrl : null,
                    inputRequest.BranchHasCommits,
                    inputRequest.Questions,
                    now,
                    now);
                await db.TransitionAsync(inProgress, awaiting, TransitionOrigin.Run(@event.WorkerRunId), domainEventDispatcher, cancellationToken);
                return;
            }

            switch (@event.MergeState)
            {
                case WorkerRunMergeState.Merged:
                    if (@event.BranchName is null || @event.PullRequestUrl is null)
                    {
                        logger.LogError(
                            "WorkerRunCompleted for issue {IssueId} has MergeState=Merged but BranchName or PullRequestUrl is null; skipping transition.",
                            @event.IssueId);
                        return;
                    }

                    CompletedIssue completed = inProgress.MarkCompleted(
                        @event.BranchName,
                        @event.PullRequestUrl,
                        now);
                    await db.TransitionAsync(inProgress, completed, TransitionOrigin.Run(@event.WorkerRunId), domainEventDispatcher, cancellationToken);
                    break;

                case WorkerRunMergeState.Open:
                    if (@event.BranchName is null || @event.PullRequestUrl is null)
                    {
                        logger.LogError(
                            "WorkerRunCompleted for issue {IssueId} has MergeState=Open but BranchName or PullRequestUrl is null; skipping transition.",
                            @event.IssueId);
                        return;
                    }

                    // RunStartedAt is always set in normal operation (from ActiveRun.StartedAt, which is non-nullable).
                    // The ?? UtcNow fallback exists only for back-compat with WorkerRunCompleted events that were
                    // serialized before this field was added and are drained across the deploy boundary, reproducing
                    // the old completion-time cutoff for exactly that bounded window.
                    // An open PR is rebased onto the default branch before the checks gate (ADR 0087).
                    RebasePendingIssue rebasePending = inProgress.MarkRebasePending(
                        @event.BranchName,
                        @event.PullRequestUrl,
                        @event.RunStartedAt ?? now,
                        now);
                    await db.TransitionAsync(inProgress, rebasePending, TransitionOrigin.Run(@event.WorkerRunId), domainEventDispatcher, cancellationToken);
                    break;

                default:
                    UnchangedIssue unchanged = inProgress.MarkUnchanged(now);
                    await db.TransitionAsync(inProgress, unchanged, TransitionOrigin.Run(@event.WorkerRunId), domainEventDispatcher, cancellationToken);
                    break;
            }

            return;
        }

        if (issue is RevisionInProgressIssue revisionInProgress)
        {
            if (@event.WorkerRunId != revisionInProgress.WorkerRunId)
            {
                logger.LogWarning(
                    "WorkerRunCompleted for issue {IssueId} has run id {EventRunId} which does not match current run id {CurrentRunId}; ignoring stale event.",
                    @event.IssueId,
                    @event.WorkerRunId,
                    revisionInProgress.WorkerRunId);
                return;
            }

            revisionInProgress.RecordGateRevertedPaths(@event.Publish?.RevertedPaths ?? []);

            if (@event.Publish?.DivergedSideBranch is { } revisionSideBranchName)
            {
                BranchDivergedIssue revisionDiverged = revisionInProgress.MarkBranchDiverged(
                    revisionSideBranchName,
                    @event.Publish.DivergenceReason ?? BranchDivergenceReason.BranchMoved,
                    now);
                await db.TransitionAsync(revisionInProgress, revisionDiverged, TransitionOrigin.Run(@event.WorkerRunId), domainEventDispatcher, cancellationToken);
                return;
            }

            if (@event.InputRequest is { } revisionInputRequest)
            {
                AwaitingInputIssue revisionAwaiting = revisionInProgress.MarkAwaitingInput(
                    revisionInputRequest.Questions,
                    now,
                    now);
                await db.TransitionAsync(revisionInProgress, revisionAwaiting, TransitionOrigin.Run(@event.WorkerRunId), domainEventDispatcher, cancellationToken);
                return;
            }

            // A ReviewFeedback revision anchors the cutoff to the newest comment it consumed, so feedback posted
            // after the consumed batch is not dropped. A revision that consumed no comments (FailedChecks,
            // RebaseConflict, or ReviewFeedback without a consumed timestamp) anchors to the run's start time, the
            // same as a first run, so a comment posted while the run was working is still read.
            // The ?? UtcNow fallback is back-compat for events serialized before RunStartedAt existed (see above).
            // Both paths rebase: a revision that pushed nothing may still be behind the default branch (ADR 0087).
            // A revision changed the branch only when it pushed a new head: it always runs against an existing branch
            // and pull request, so their presence says nothing about this run. An event serialized before runs were
            // published carries no Publish facts and keeps the older branch-and-pull-request rule.
            DateTimeOffset revisionRunStartedAt = @event.RunStartedAt ?? now;
            bool revisionPushed = @event.Publish is { } revisionPublish
                ? revisionPublish.PushedHeadSha is not null
                : @event.BranchName is not null && @event.PullRequestUrl is not null;
            if (revisionPushed)
            {
                RebasePendingIssue revisionRebasePending = revisionInProgress.MarkRebasePending(revisionRunStartedAt, now);
                await db.TransitionAsync(revisionInProgress, revisionRebasePending, TransitionOrigin.Run(@event.WorkerRunId), domainEventDispatcher, cancellationToken);
            }
            else
            {
                RebasePendingIssue revisionRebasePending = revisionInProgress.MarkUnchangedRebasePending(revisionRunStartedAt, now);
                await db.TransitionAsync(revisionInProgress, revisionRebasePending, TransitionOrigin.Run(@event.WorkerRunId), domainEventDispatcher, cancellationToken);
            }

            return;
        }

        logger.LogWarning(
            "WorkerRunCompleted received for issue {IssueId} but it is not InProgress (state: {State}); ignoring.",
            @event.IssueId,
            issue?.GetType().Name ?? "not found");
    }
}
