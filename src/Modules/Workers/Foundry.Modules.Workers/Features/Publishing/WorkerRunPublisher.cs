using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.HostPauses;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.Publish;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Shared.Infrastructure.Docker;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using WorkerRunFailedEvent = Foundry.Modules.Workers.Contracts.WorkerRunFailed;

namespace Foundry.Modules.Workers.Features.Publishing;

/// <summary>
/// Publishes a run whose container ended (ADR 0100): the Publisher pushes its Run bundle, code opens the pull request
/// or comments on the open one, and the outcome is resolved and applied. Each step is recorded on the run, so a retry
/// after a failure resumes where it stopped and never pushes, opens or comments twice.
/// </summary>
internal sealed class WorkerRunPublisher(
    DbContext dbContext,
    IPublisher publisher,
    IRepositoryDispatchQueries repositoryDispatchQueries,
    IRunPublishingCommands runPublishingCommands,
    IPostExitProviderQueries postExitProviderQueries,
    IIssueContentQueries issueContentQueries,
    IIssueQueries issueQueries,
    IGlobalSettingsQueries settingsQueries,
    IContainerOutputParser containerOutputParser,
    WorkerOutcomeResolver resolver,
    WorkerOutcomeApplier outcomeApplier,
    IWorkerOrchestrator orchestrator,
    IIntegrationEventDispatcher integrationEventDispatcher,
    IDomainEventDispatcher domainEventDispatcher,
    ISystemNotificationBroadcaster broadcaster,
    TimeProvider timeProvider,
    ILogger<WorkerRunPublisher> logger)
{
    internal const string MissingTokenReason = "No account token is configured for the repository.";

    /// <summary>Runs every publish step still to do for <paramref name="run"/>.</summary>
    public async Task PublishAsync(PublishingRun run, CancellationToken cancellationToken)
    {
        if (!run.HasPublished && !await PushAsync(run, cancellationToken))
        {
            return;
        }

        if (run.PullRequestSettledAt is null && !await SettlePullRequestAsync(run, cancellationToken))
        {
            return;
        }

        await ResolveAsync(run, cancellationToken);
    }

    /// <summary>Starts the scheduled retry of a publish that failed transiently.</summary>
    public async Task<PublishingRun> RetryAsync(PublishFailedRun failed, CancellationToken cancellationToken)
    {
        PublishingRun publishing = failed.RetryPublish(timeProvider.GetUtcNow());
        await integrationEventDispatcher.DispatchAsync(
            [new WorkerRunPublishPhaseChanged(failed.Id, failed.SubjectIssueId.Value, WorkerRunPublishPhase.Publishing)],
            cancellationToken);
        await dbContext.TransitionAsync(failed, publishing, domainEventDispatcher, cancellationToken);
        return publishing;
    }

    /// <summary>
    /// <paramref name="run"/>'s repository cannot publish now: it waits as a <see cref="PublishFailedRun"/>, spending no
    /// attempt, until a tick finds the hold cleared and retries it.
    /// </summary>
    public async Task HoldAsync(PublishingRun run, PublishHeldBy cause, CancellationToken cancellationToken)
    {
        PublishFailedRun held = run.Hold(cause, timeProvider.GetUtcNow());
        await integrationEventDispatcher.DispatchAsync(
            [new WorkerRunPublishPhaseChanged(run.Id, run.SubjectIssueId.Value, WorkerRunPublishPhase.Held)],
            cancellationToken);
        await dbContext.TransitionAsync(run, held, domainEventDispatcher, cancellationToken);

        logger.LogInformation("Publishing worker run {WorkerRunId} is held: {Cause}.", run.Id, cause.Describe());
    }

    /// <summary>
    /// A due retry stays held; only a new cause is saved and shown, so a hold that lasts writes and raises nothing each
    /// tick.
    /// </summary>
    public async Task HoldAsync(PublishFailedRun failed, PublishHeldBy cause, CancellationToken cancellationToken)
    {
        if (!failed.HoldBy(cause))
        {
            return;
        }

        await integrationEventDispatcher.DispatchAsync(
            [new WorkerRunPublishPhaseChanged(failed.Id, failed.SubjectIssueId.Value, WorkerRunPublishPhase.Held)],
            cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Publish retry of worker run {WorkerRunId} is held: {Cause}.", failed.Id, cause.Describe());
    }

    /// <summary>
    /// The Hand-off volume of an unpublished run reached its time to live: it is deleted and the run discarded, and its
    /// issue resumes from whatever the branch holds.
    /// </summary>
    public async Task DiscardAsync<TRun>(TRun run, CancellationToken cancellationToken)
        where TRun : UnpublishedRun, IDiscardableRun
    {
        await RunDiscarder.DiscardAsync(dbContext, orchestrator, domainEventDispatcher, run, run.Discard(), cancellationToken);

        logger.LogWarning(
            "Worker run {WorkerRunId} was discarded: its commits were not published within {TimeToLive}.",
            run.Id,
            PublishRetryPolicy.HandOffTimeToLive);
    }

    private async Task<bool> PushAsync(PublishingRun run, CancellationToken cancellationToken)
    {
        // A run dispatched before runs were prepared has no base to check a Run bundle against; it pushed its own work.
        if (run.Base is not { } runBase)
        {
            run.RecordPublished(new PublishResult.NothingToPublish(), timeProvider.GetUtcNow());
            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }

        // Resolved at publish time rather than carried on any event: outbox payloads are plaintext (#800).
        RepositoryDispatchInfo? dispatchInfo = await repositoryDispatchQueries.GetDispatchInfoAsync(
            run.MonitoredRepositoryId,
            cancellationToken);

        if (dispatchInfo?.AccountToken is not { Length: > 0 } gitPat)
        {
            await FailPublishAsync(run, MissingTokenReason, transient: false, cancellationToken);
            return false;
        }

        Result<CommitIdentity> identityResult = await runPublishingCommands.GetCommitIdentityAsync(
            run.MonitoredRepositoryId,
            cancellationToken);

        if (identityResult is not Result<CommitIdentity>.Success { Value: { } identity })
        {
            Error error = ((Result<CommitIdentity>.Failure)identityResult).Error;
            string reason = $"Reading the account identity failed: {error.Message}";
            if (error.Code is RunPublishingErrors.RejectedCode)
            {
                await FailRejectedPublishAsync(run, reason, cancellationToken);
                return false;
            }

            await FailPublishAsync(run, reason, RunPublishingErrors.IsTransient(error), cancellationToken);
            return false;
        }

        WorkerResourceLimitsSnapshot limits = await settingsQueries.GetWorkerResourceLimitsAsync(cancellationToken);

        PublishResult result = await publisher.PublishAsync(
            new PublishRequest(
                run.Id,
                run.SubjectIssueId,
                dispatchInfo.CloneUrl,
                gitPat,
                run.BranchName,
                runBase,
                identity,
                limits,
                run.ConfirmedFindings)
            {
                Screenshots = ScreenshotUploads.For(dispatchInfo.Provider, dispatchInfo.IssueApiUrlBase, run.ListedScreenshots),
            },
            cancellationToken);

        if (result is PublishResult.Failed { Unreachable: true } unreachable)
        {
            await FailUnreachablePublishAsync(run, unreachable.Reason, dispatchInfo.Host, cancellationToken);
            return false;
        }

        if (result is PublishResult.Failed { Refused: true } refused)
        {
            await FailRefusedPublishAsync(run, refused.Reason, cancellationToken);
            return false;
        }

        if (result is PublishResult.Failed { Rejected: true } rejected)
        {
            await FailRejectedPublishAsync(run, rejected.Reason, cancellationToken);
            return false;
        }

        if (result is PublishResult.Failed failed)
        {
            await FailPublishAsync(run, failed.Reason, failed.Transient, cancellationToken);
            return false;
        }

        if (result is PublishResult.SecretDetected secretDetected)
        {
            await BlockPublishAsync(run, secretDetected.Findings, cancellationToken);
            return false;
        }

        run.RecordPublished(result, timeProvider.GetUtcNow());
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Worker run {WorkerRunId} published: {Result}.", run.Id, result.GetType().Name);
        return true;
    }

    /// <summary>
    /// Opens the pull request for a run that finished its turn, or posts the run's summary on the open one. A run that
    /// failed, was stopped, asked a question or diverged publishes to its branch only.
    /// </summary>
    private async Task<bool> SettlePullRequestAsync(PublishingRun run, CancellationToken cancellationToken)
    {
        if (!run.Exit.FinishedCleanly
            || run.AsksForInput
            || run.DivergedSideBranch is not null)
        {
            return await RecordPullRequestSettledAsync(run, cancellationToken);
        }

        Result<MergeRequestByBranch> mergeRequest = await postExitProviderQueries.GetMergeRequestByBranchAsync(
            run.MonitoredRepositoryId,
            run.BranchName.Value,
            run.PublishedHead,
            cancellationToken);

        if (mergeRequest is Result<MergeRequestByBranch>.Failure lookupFailure)
        {
            await FailPublishAsync(run, $"Looking up the pull request failed: {lookupFailure.Error.Message}", transient: true, cancellationToken);
            return false;
        }

        MergeRequestByBranch existing = ((Result<MergeRequestByBranch>.Success)mergeRequest).Value;

        Result step = existing.Presence switch
        {
            MergeRequestPresence.None => await OpenPullRequestAsync(run, cancellationToken),
            MergeRequestPresence.Open when run.PublishedHead is not null && existing.WebUrl is { } url =>
                await PostSummaryAsync(run, url, cancellationToken),
            _ => Result.Ok(),
        };

        if (step is Result.Failure { Error.Code: RunPublishingErrors.RefusedCode } refused)
        {
            await FailRefusedPublishAsync(run, refused.Error.Message, cancellationToken);
            return false;
        }

        if (step is Result.Failure { Error.Code: RunPublishingErrors.RejectedCode } rejected)
        {
            await FailRejectedPublishAsync(run, rejected.Error.Message, cancellationToken);
            return false;
        }

        if (step is Result.Failure stepFailure)
        {
            await FailPublishAsync(
                run,
                stepFailure.Error.Message,
                RunPublishingErrors.IsTransient(stepFailure.Error),
                cancellationToken);
            return false;
        }

        return await RecordPullRequestSettledAsync(run, cancellationToken);
    }

    private async Task<Result> OpenPullRequestAsync(PublishingRun run, CancellationToken cancellationToken)
    {
        int branchCommits = run.PublishedBranchCommitCount ?? await CountBranchCommitsAsync(run, cancellationToken);

        // A branch with nothing beyond the default branch has nothing to propose.
        if (branchCommits == 0)
        {
            return Result.Ok();
        }

        Result<IssueDetail> issueResult = await issueQueries.GetIssueDetailAsync(run.SubjectIssueId, cancellationToken);
        if (issueResult is not Result<IssueDetail>.Success { Value: { } issue })
        {
            return Result.Fail(RunPublishingErrors.Transient("Reading the issue for the pull request failed."));
        }

        PullRequestText text = BuildPullRequestText(
            run,
            issue,
            PullRequestDescription.TryCreate(run.PullRequestDescriptionDraft),
            await ChooseShownImagesAsync(run, cancellationToken),
            pullRequestUrl: null);

        Result<string> opened = await runPublishingCommands.OpenPullRequestAsync(
            run.MonitoredRepositoryId,
            run.BranchName.Value,
            text.Title,
            text.Body,
            cancellationToken);

        if (opened is Result<string>.Failure openFailure)
        {
            return Result.Fail(new Error(openFailure.Error.Code, $"Opening the pull request failed: {openFailure.Error.Message}"));
        }

        // Also recorded when the provider answered with a pull request already open for the branch: a body Foundry did
        // not send never hashes to this, so it is never replaced.
        run.RecordPullRequestBodyHash(PullRequestBodyHash.Hash(text.Body));

        logger.LogInformation(
            "Worker run {WorkerRunId} opened pull request {PullRequestUrl}.",
            run.Id,
            ((Result<string>.Success)opened).Value);
        return Result.Ok();
    }

    private async Task<Result> PostSummaryAsync(PublishingRun run, string pullRequestUrl, CancellationToken cancellationToken)
    {
        // The run publishes before its completion moves the issue on, so the issue still reports this run's kind.
        Result<IssueDetail> issueResult = await issueQueries.GetIssueDetailAsync(run.SubjectIssueId, cancellationToken);
        if (issueResult is not Result<IssueDetail>.Success { Value: { } issue })
        {
            return Result.Fail(RunPublishingErrors.Transient("Reading the issue for the run summary failed."));
        }

        Result replaced = await ReplaceUneditedBodyAsync(run, issue, pullRequestUrl, cancellationToken);
        if (replaced is Result.Failure)
        {
            return replaced;
        }

        string body = PullRequestText.SummaryComment(
            issue.RunKind,
            PullRequestDescription.TryCreate(run.PullRequestDescriptionDraft),
            run.PublishedCommitSubjects,
            run.RevertedFiles,
            run.GenericFindings,
            run.FalsePositiveConfirmation,
            run.Screenshots,
            run.ScreenshotRequirement,
            pullRequestUrl,
            run.DescriptionItems);

        Result posted = await runPublishingCommands.PostRunSummaryAsync(
            run.MonitoredRepositoryId,
            pullRequestUrl,
            body,
            cancellationToken);

        return posted is Result.Failure postFailure
            ? Result.Fail(new Error(postFailure.Error.Code, $"Posting the run summary failed: {postFailure.Error.Message}"))
            : posted;
    }

    /// <summary>
    /// Replaces the open pull request's body with this run's description while the live body still hashes to the body
    /// Foundry last wrote (ADR 0100), so the description follows the work and a person's edit is never overwritten.
    /// </summary>
    private async Task<Result> ReplaceUneditedBodyAsync(
        PublishingRun run,
        IssueDetail issue,
        string pullRequestUrl,
        CancellationToken cancellationToken)
    {
        // Without a description the body would fall back to this run's commits only, narrower than the branch's change.
        if (PullRequestDescription.TryCreate(run.PullRequestDescriptionDraft) is not { } description)
        {
            return Result.Ok();
        }

        // A retry after this run replaced the body compares with its own hash.
        PullRequestBodyHash? written = run.PullRequestBodyHash
            ?? await FindLastWrittenBodyHashAsync(run, cancellationToken);
        if (written is null)
        {
            return Result.Ok();
        }

        Result<string> live = await issueContentQueries.GetPullRequestDescriptionAsync(
            run.MonitoredRepositoryId,
            pullRequestUrl,
            cancellationToken);
        if (live is not Result<string>.Success { Value: { } liveBody })
        {
            logger.LogWarning(
                "Worker run {WorkerRunId} left the description of the pull request for issue #{IssueNumber} unchanged: reading it failed: {Error}",
                run.Id,
                issue.IssueNumber,
                ((Result<string>.Failure)live).Error.Message);
            return Result.Ok();
        }

        if (PullRequestBodyHash.Hash(liveBody) != written)
        {
            return Result.Ok();
        }

        string body = BuildPullRequestText(
            run,
            issue,
            description,
            await ChooseShownImagesAsync(run, cancellationToken),
            pullRequestUrl).Body;

        Result updated = await runPublishingCommands.UpdatePullRequestBodyAsync(
            run.MonitoredRepositoryId,
            pullRequestUrl,
            body,
            cancellationToken);
        if (updated is Result.Failure updateFailure)
        {
            return Result.Fail(new Error(
                updateFailure.Error.Code,
                $"Replacing the pull request description failed: {updateFailure.Error.Message}"));
        }

        run.RecordPullRequestBodyHash(PullRequestBodyHash.Hash(body));
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Worker run {WorkerRunId} replaced the unedited description of pull request {PullRequestUrl}.",
            run.Id,
            pullRequestUrl);
        return Result.Ok();
    }

    // Each transition replaces the run's row, and the branch is mapped per state, so the runs are filtered in memory.
    private async Task<PullRequestBodyHash?> FindLastWrittenBodyHashAsync(PublishingRun run, CancellationToken cancellationToken)
    {
        List<WorkerRun> earlier = await dbContext.Set<WorkerRun>()
            .AsNoTracking()
            .Where(r => r.IssueId == run.IssueId && r.Id != run.Id && r.PullRequestBodyHash != null)
            .ToListAsync(cancellationToken);

        return earlier
            .Where(r => BranchOf(r) == run.BranchName)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => r.PullRequestBodyHash)
            .FirstOrDefault();
    }

    private static BranchName? BranchOf(WorkerRun run) => run switch
    {
        UnpublishedRun unpublished => unpublished.BranchName,
        CompletedRun completed => completed.BranchName,
        FailedRun failed => failed.BranchName,
        _ => null,
    };

    private static PullRequestText BuildPullRequestText(
        PublishingRun run,
        IssueDetail issue,
        PullRequestDescription? description,
        IReadOnlyList<Screenshot.Attached> shownImages,
        string? pullRequestUrl) =>
        PullRequestText.Build(
            KindOf(issue.Kind.Kind),
            PullRequestSummary.TryCreate(run.PullRequestSummary),
            description,
            issue.Title,
            issue.IssueNumber,
            run.PublishedCommitSubjects,
            run.RevertedFiles,
            run.GenericFindings,
            run.FalsePositiveConfirmation,
            run.Screenshots,
            run.ScreenshotRequirement,
            shownImages,
            pullRequestUrl,
            run.DescriptionItems);

    // The body keeps the latest images when this run attached none (a checks_fix run changes no UI). Branches are not
    // filtered, so a pull request opened after a closed one still finds the set. An earlier run's failed uploads are not
    // repeated: only its attached images carry forward.
    private async Task<IReadOnlyList<Screenshot.Attached>> ChooseShownImagesAsync(PublishingRun run, CancellationToken cancellationToken)
    {
        Screenshot.Attached[] own = [.. run.Screenshots.OfType<Screenshot.Attached>()];
        if (own.Length > 0)
        {
            return own;
        }

        // Each transition replaces the run's row, so the runs are filtered in memory.
        List<WorkerRun> earlier = await dbContext.Set<WorkerRun>()
            .AsNoTracking()
            .Where(r => r.IssueId == run.IssueId && r.Id != run.Id)
            .ToListAsync(cancellationToken);

        return earlier
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => (IReadOnlyList<Screenshot.Attached>)[.. r.Screenshots.OfType<Screenshot.Attached>()])
            .FirstOrDefault(images => images.Count > 0)
            ?? [];
    }

    private async Task<int> CountBranchCommitsAsync(PublishingRun run, CancellationToken cancellationToken)
    {
        Result<BranchCommitSummary> summary = await postExitProviderQueries.GetBranchCommitSummaryAsync(
            run.MonitoredRepositoryId,
            run.BranchName.Value,
            cancellationToken);

        return summary is Result<BranchCommitSummary>.Success { Value: { } commits } ? commits.CommitCount : 0;
    }

    private async Task<bool> RecordPullRequestSettledAsync(PublishingRun run, CancellationToken cancellationToken)
    {
        run.RecordPullRequestSettled(timeProvider.GetUtcNow());
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task ResolveAsync(PublishingRun run, CancellationToken cancellationToken)
    {
        WorkerOutcome outcome = await ResolveOutcomeAsync(run, cancellationToken);

        if (outcome is WorkerOutcome.Indeterminate indeterminate)
        {
            logger.LogWarning(
                "Worker run {WorkerRunId} is published but its outcome is indeterminate: {Error}. Leaving for next tick.",
                run.Id,
                indeterminate.Error);
            return;
        }

        await outcomeApplier.ApplyAsync(outcome, run, cancellationToken);
        await orchestrator.DeleteHandOffVolumeAsync(run.Id, cancellationToken);
    }

    private async Task<WorkerOutcome> ResolveOutcomeAsync(PublishingRun run, CancellationToken cancellationToken)
    {
        RunResultSummary? summary = containerOutputParser.ParseRunResultSummary(run.ContainerOutput);

        // The run's work is safe on a side branch; its issue waits for a person to merge it (or retry).
        if (run.DivergedSideBranch is not null)
        {
            return new WorkerOutcome.Unchanged(run.BranchName, run.ContainerOutput, summary);
        }

        switch (run.StopReason)
        {
            case RunStopReason.TimedOut:
                return await StoppedRunOutcomeBuilder.BuildAsync(
                    run,
                    new FailureReason.TimedOut(),
                    run.ContainerOutput,
                    summary,
                    postExitProviderQueries,
                    cancellationToken);

            case RunStopReason.Cancelled:
                return await resolver.TryResolveExistingPullRequestAsync(run, run.ContainerOutput, summary, cancellationToken)
                    ?? await StoppedRunOutcomeBuilder.BuildAsync(
                        run,
                        new FailureReason.Cancelled(),
                        run.ContainerOutput,
                        summary,
                        postExitProviderQueries,
                        cancellationToken);

            default:
                WorkerStatus? status = run.ExitCode is null
                    ? null
                    : new WorkerStatus(IsRunning: false, run.ExitCode, run.ExitedAt, run.OomKilled);
                return await resolver.ResolveAsync(run, status, run.ContainerOutput, run.Verdict, cancellationToken);
        }
    }

    // The findings are stored on the run; the event and the log carry only their number, never what they matched.
    private async Task BlockPublishAsync(
        PublishingRun run,
        IReadOnlyList<SecretFinding> findings,
        CancellationToken cancellationToken)
    {
        PublishBlockedRun blocked = run.BlockPublish(findings, timeProvider.GetUtcNow());

        await integrationEventDispatcher.DispatchAsync(
            [
                new WorkerRunPublishPhaseChanged(run.Id, run.SubjectIssueId.Value, Phase: null),
                new WorkerRunPublishBlocked(run.Id, run.SubjectIssueId.Value, run.BranchName.Value, findings.Count),
            ],
            cancellationToken);
        await dbContext.TransitionAsync(run, blocked, domainEventDispatcher, cancellationToken);

        logger.LogWarning(
            "Publishing worker run {WorkerRunId} was blocked: the diff gate found {FindingCount} possible secret(s), so nothing was pushed.",
            run.Id,
            findings.Count);
    }

    /// <summary>
    /// The Publisher could not reach the provider: the attempt fails transiently, and the run's host is paused in the
    /// same save, as a Prepare <c>provider_unreachable</c> pauses it. Until a probe clears the pause, the publishing loop
    /// holds this run's retry and every other publish to the host, so an outage spends no attempts (#885).
    /// </summary>
    private async Task FailUnreachablePublishAsync(
        PublishingRun run,
        string reason,
        string host,
        CancellationToken cancellationToken)
    {
        bool paused = await HostPauseStaging.StageAsync(dbContext, host, timeProvider.GetUtcNow(), logger, cancellationToken);

        await FailPublishAsync(run, reason, transient: true, cancellationToken);

        if (paused)
        {
            logger.LogWarning(
                "Dispatch and publishing to {Host} are paused: its provider is unreachable. A probe re-checks it and resumes them.",
                host);
            await HostPauseBroadcast.SendAsync(broadcaster, hostPaused: true, logger, cancellationToken);
        }
    }

    /// <summary>
    /// The provider refused the account token: the attempt is retried with backoff, and Monitoring is told in the same
    /// save, so it re-probes the repository's write access (ADR 0054). While the probe is not <c>Granted</c> again, the
    /// Publish Hold keeps the retries waiting without spending an attempt.
    /// </summary>
    private async Task FailRefusedPublishAsync(PublishingRun run, string reason, CancellationToken cancellationToken)
    {
        await integrationEventDispatcher.DispatchAsync(
            [new WorkerRunAccessRefused(run.Id, run.MonitoredRepositoryId.Value)],
            cancellationToken);

        await FailPublishAsync(run, reason, transient: true, cancellationToken);
    }

    /// <summary>
    /// The provider rejected the account token: the attempt is retried with backoff, and Monitoring is told in the same
    /// save, so it confirms the account's token. Once the account is Invalid, the Publish Hold keeps the retries waiting
    /// without spending an attempt until its token is Valid again.
    /// </summary>
    private async Task FailRejectedPublishAsync(PublishingRun run, string reason, CancellationToken cancellationToken)
    {
        await integrationEventDispatcher.DispatchAsync(
            [new WorkerRunTokenRejected(run.Id, run.MonitoredRepositoryId.Value)],
            cancellationToken);

        await FailPublishAsync(run, reason, transient: true, cancellationToken);
    }

    private async Task FailPublishAsync(PublishingRun run, string reason, bool transient, CancellationToken cancellationToken)
    {
        string redacted = SecretRedactor.Redact(reason);
        PublishFailedRun failed = run.FailPublish(redacted, transient, timeProvider.GetUtcNow());

        if (failed.IsExhausted)
        {
            FailureReason failure = new FailureReason.PublishFailed(redacted);
            await integrationEventDispatcher.DispatchAsync(
                [
                    new WorkerRunPublishPhaseChanged(run.Id, run.SubjectIssueId.Value, Phase: null),
                    new WorkerRunFailedEvent(run.Id, run.SubjectIssueId.Value, failure.Summary, failure.CategoryToken, run.BranchName.Value),
                ],
                cancellationToken);
        }
        else
        {
            await integrationEventDispatcher.DispatchAsync(
                [new WorkerRunPublishPhaseChanged(run.Id, run.SubjectIssueId.Value, WorkerRunPublishPhase.Retrying)],
                cancellationToken);
        }

        await dbContext.TransitionAsync(run, failed, domainEventDispatcher, cancellationToken);

        logger.LogWarning(
            "Publishing worker run {WorkerRunId} failed (attempt {Attempt} of {MaxAttempts}, {Kind}): {Reason}",
            run.Id,
            failed.FailedPublishAttempts,
            PublishRetryPolicy.MaxAttempts,
            transient ? "transient" : "permanent",
            redacted);
    }

    private static PullRequestKind KindOf(string? kind) => kind switch
    {
        "feature" => PullRequestKind.Feature,
        "bug" => PullRequestKind.Bug,
        "refactor" => PullRequestKind.Refactor,
        "documentation" => PullRequestKind.Documentation,
        _ => PullRequestKind.Unclassified,
    };
}
