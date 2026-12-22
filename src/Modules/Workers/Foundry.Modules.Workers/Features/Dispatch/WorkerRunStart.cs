using System.Diagnostics;
using System.Globalization;
using System.Text;

using Foundry.Modules.Credentials.Contracts.Queries;
using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.DependencyScan;
using Foundry.Modules.Workers.Features.HostPauses;
using Foundry.Modules.Workers.Features.ImageBuild;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Postmortems;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Modules.Workers.Features.Vetting;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Shared.Infrastructure.Docker;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Dispatch;

/// <summary>
/// Starts one <see cref="StartingRun"/> from the claim it carries: reads the issue, pre-creates its branch, has the
/// Publisher prepare its base and starts its container, ending it active, completed or failed. Runs off the outbox
/// relay in <see cref="WorkerRunStarter"/>, one scope per run.
/// </summary>
internal sealed class WorkerRunStart(
    DbContext dbContext,
    IWorkerOrchestrator orchestrator,
    IPublisher publisher,
    IDomainEventDispatcher domainEventDispatcher,
    IIntegrationEventDispatcher integrationEventDispatcher,
    IGlobalSettingsQueries settingsQueries,
    ICredentialQueries credentialQueries,
    IPostExitProviderQueries postExitProviderQueries,
    IFailingJobLogQueries failingJobLogQueries,
    IIssueImageQueries reviewImageQueries,
    IWorkerRoleCatalogStore roleCatalog,
    IRepositoryDispatchQueries repositoryDispatchQueries,
    IIssueContentQueries issueContentQueries,
    IIssueRunFactQueries issueRunFactQueries,
    IRetrospectiveInputQueries retrospectiveInputQueries,
    IVettingInputQueries vettingInputQueries,
    IPostmortemSuggestionQueries postmortemSuggestionQueries,
    ITrackerContextQueries trackerContextQueries,
    ISystemNotificationBroadcaster broadcaster,
    IWorkerHostEntryResolver hostEntryResolver,
    IDependencyScanner dependencyScanner,
    IPipelineResultQueries pipelineResultQueries,
    IChecksRunQueries checksRunQueries,
    ILogger<WorkerRunStart> logger)
{
    private const string NuGetConfigVariable = "FOUNDRY_NUGET_CONFIG";
    private const string PackageProxyUrlVariable = "FOUNDRY_PACKAGE_PROXY_URL";
    private const string RunSubjectVariable = "RUN_SUBJECT";
    private const string LanguageRulesVariable = "WORKER_LANGUAGE_RULES";
    private const string SourceCommitVariable = "SOURCE_COMMIT";
    private const string CodeIntelligenceVariable = "WORKER_CODE_INTELLIGENCE";

    private static readonly Error EmptyGitPatError =
        new("Worker.EmptyGitPat", "No Git PAT configured for this account. Set the account token in Settings.");

    /// <summary>
    /// Starts run <paramref name="workerRunId"/> with <paramref name="sourceToken"/>, the Run Source Token minted when its
    /// start was attempted. A run that is no longer starting, or carries no claim, is left alone.
    /// </summary>
    public async Task StartAsync(WorkerRunId workerRunId, RunSourceToken sourceToken, CancellationToken cancellationToken)
    {
        StartingRun? startingRun = await dbContext.Set<StartingRun>()
            .FirstOrDefaultAsync(run => run.Id == workerRunId, cancellationToken);

        if (startingRun?.AuditId is { } auditId && startingRun.Claim is null)
        {
            await StartWithoutIssueAsync(startingRun, auditId, sourceToken, cancellationToken);
            return;
        }

        if (startingRun is { SuggestionId: { } suggestionId, VettingId: { } vettingId, Claim: null })
        {
            await StartVettingAsync(startingRun, suggestionId, vettingId, cancellationToken);
            return;
        }

        if (startingRun?.FinishedIssue is { } finishedIssue && startingRun.Claim is null)
        {
            await StartForFinishedIssueAsync(startingRun, finishedIssue, sourceToken, cancellationToken);
            return;
        }

        if (startingRun?.Claim is not { } claimed)
        {
            return;
        }

        WorkerRoleCatalog? catalog = roleCatalog.Current;
        RunModel runModel = new(startingRun.Demand, startingRun.Model ?? string.Empty, startingRun.Effort ?? string.Empty);

        // The profile comes from the role's definition, never its name (ADR 0098). A role the catalog does not hold is
        // failed by BuildSpecAsync; until then it is treated as Full, as every run was before profiles.
        bool restricted = catalog?.Content.Find(startingRun.Role) is { Capability: WorkerCapability.Restricted };

        // Every run gets the issue from this read rather than from the provider (ADR 0098, ADR 0100): the run works
        // from this dispatch-time snapshot, and no run starts without it.
        Result<IssueContent> contentResult = await issueContentQueries.GetIssueContentAsync(
            claimed.MonitoredRepositoryId,
            claimed.IssueNumber,
            cancellationToken);

        if (contentResult is not Result<IssueContent>.Success { Value: { } issueContent })
        {
            await FailBeforeContainerAsync(
                startingRun,
                claimed.IssueNumber,
                "reading the issue content failed",
                ((Result<IssueContent>.Failure)contentResult).Error,
                cancellationToken);
            return;
        }

        // The tracker read never fails: whatever it could not read is named in the context it returns.
        TrackerContext trackerContext = await trackerContextQueries.GetTrackerContextAsync(
            claimed.MonitoredRepositoryId,
            claimed.IssueNumber,
            issueContent,
            cancellationToken);

        // A restricted run gets no branch.
        if (!restricted)
        {
            if (claimed.BranchName is not { } branchName)
            {
                // Only a restricted run is dispatched without a branch; a full run without one cannot start.
                await FailBeforeContainerAsync(
                    startingRun,
                    claimed.IssueNumber,
                    "branch pre-creation failed",
                    new Error("Worker.MissingBranch", $"The '{startingRun.Role.Name}' run was claimed without a branch."),
                    cancellationToken);
                return;
            }

            Result<bool> branchResult = await postExitProviderQueries.CreateBranchAsync(
                claimed.MonitoredRepositoryId,
                branchName.Value,
                cancellationToken);

            if (branchResult is Result<bool>.Failure branchFailure)
            {
                await FailBeforeContainerAsync(startingRun, claimed.IssueNumber, "branch pre-creation failed", branchFailure.Error, cancellationToken);
                return;
            }
        }

        // A review reads the commit its context names (ADR 0114); a malformed one fails before anything is prepared.
        ReviewDispatch? review = null;

        if (claimed.Context is DispatchContext.Review reviewContext)
        {
            Result<ReviewDispatch> reviewResult = ReviewDispatch.From(reviewContext);

            if (reviewResult is Result<ReviewDispatch>.Failure reviewFailure)
            {
                await FailBeforeContainerAsync(startingRun, claimed.IssueNumber, "reading the review target failed", reviewFailure.Error, cancellationToken);
                return;
            }

            review = ((Result<ReviewDispatch>.Success)reviewResult).Value;
        }

        RepositoryDispatchInfo? dispatchInfo = await repositoryDispatchQueries.GetDispatchInfoAsync(
            claimed.MonitoredRepositoryId,
            cancellationToken);

        if (GitPatOf(dispatchInfo) is not { } gitPat)
        {
            await FailWithContainerErrorAsync(startingRun, claimed.IssueNumber, EmptyGitPatError, cancellationToken);
            return;
        }

        // The Publisher fetches with the token and leaves a base bundle for the worker, so the worker's own spec
        // carries no GIT_PAT (ADR 0100). Without a base bundle no worker starts. It runs before the spec is built
        // because a review's prompt shows the facts computed from what it prepared.
        long prepareStartedAt = Stopwatch.GetTimestamp();
        PrepareOutcome prepareOutcome = await publisher.PrepareAsync(
            new PrepareRequest(
                HandOffVolume.ForRun(startingRun.Id),
                claimed.CloneUrl,
                gitPat,
                RunBranchToPrepare(claimed, restricted),
                await settingsQueries.GetWorkerResourceLimitsAsync(cancellationToken),
                review?.Target),
            cancellationToken);
        startingRun.RecordPrepareDuration(Stopwatch.GetElapsedTime(prepareStartedAt));

        if (prepareOutcome is PrepareOutcome.Failed prepareFailure)
        {
            await FailPreparationAsync(startingRun, prepareFailure, dispatchInfo, claimed.MonitoredRepositoryId, claimed.IssueNumber, cancellationToken);
            return;
        }

        PrepareOutcome.Prepared prepared = (PrepareOutcome.Prepared)prepareOutcome;
        SuppliedReviewFacts? reviewFacts = null;

        if (review is not null)
        {
            Result<SuppliedReviewFacts> factsResult = review.FactsFrom(prepared, issueContent.Body);

            if (factsResult is Result<SuppliedReviewFacts>.Failure factsFailure)
            {
                await FailWithContainerErrorAsync(startingRun, claimed.IssueNumber, factsFailure.Error, cancellationToken);
                return;
            }

            reviewFacts = ((Result<SuppliedReviewFacts>.Success)factsResult).Value;
        }

        if (claimed.Context is DispatchContext.Review carriedContext
            && reviewFacts is not null
            && await CarriedApproval.FindAsync(dbContext, claimed.IssueId, carriedContext, reviewFacts, cancellationToken) is { } carried)
        {
            await CompleteCarriedAsync(startingRun, claimed, prepared, trackerContext, reviewFacts, carried, cancellationToken);
            return;
        }

        // Scanned after the carried-approval check, which scans nothing, and before the prompt is built, so the prompt and
        // the recorded facts carry what the change introduced.
        if (reviewFacts is not null)
        {
            reviewFacts = reviewFacts.WithDependencyScan(
                await ScanDependenciesAsync(startingRun, claimed, prepared, reviewFacts, sourceToken, cancellationToken));
        }

        // Read after the carried-approval check, which supplies no pipeline. Only a passed checks gate has a finished
        // pipeline whose job results a criterion can rest on (ADR 0143).
        if (reviewFacts is not null && review!.ChecksPassed)
        {
            reviewFacts = reviewFacts.WithPipeline(
                await ReadPipelineAsync(startingRun, claimed, reviewFacts.PullRequestUrl.Value, reviewFacts.ReviewedCommit, cancellationToken));
        }

        // Read after the carried-approval check, so a carried review makes no provider call for it.
        ReviewPromptInput? reviewPrompt = reviewFacts is null
            ? null
            : new ReviewPromptInput(
                reviewFacts,
                await ReadPullRequestDescriptionAsync(startingRun, claimed, reviewFacts.PullRequestUrl, cancellationToken))
            {
                Screenshots = await ReadMountableScreenshotsAsync(claimed.IssueId, cancellationToken),
            };

        Result<WorkerContainerSpec> specResult = await BuildSpecAsync(
            startingRun,
            SpecSubject.Of(claimed),
            catalog,
            issueContent,
            trackerContext,
            reviewPrompt,
            runModel,
            sourceToken,
            postmortemInput: null,
            await ReadIssueImagesAsync(SpecSubject.Of(claimed), issueContent, trackerContext, cancellationToken),
            prepared.Base.DefaultBranchHead,
            checksRunByFoundry: dispatchInfo!.BranchRulesUnavailableOnPlan,
            cancellationToken);

        if (specResult is not Result<WorkerContainerSpec>.Success { Value: { } spec })
        {
            await FailWithContainerErrorAsync(
                startingRun,
                claimed.IssueNumber,
                ((Result<WorkerContainerSpec>.Failure)specResult).Error,
                cancellationToken);
            return;
        }

        startingRun.RecordPreparedBase(prepared.Base, claimed.MonitoredRepositoryId);
        startingRun.RecordSuppliedOpenIssues(trackerContext);
        startingRun.RecordSuppliedSpecHash(issueContent.SpecHash);

        if (reviewFacts is not null)
        {
            startingRun.RecordSuppliedReviewFacts(reviewFacts);
        }

        await StartContainerAsync(startingRun, spec, claimed.BranchName, claimed.MonitoredRepositoryId, claimed.IssueNumber, cancellationToken);
    }

    /// <summary>
    /// Completes the review with the issue's latest approval carried to the reviewed commit (ADR 0113): the change is
    /// unchanged since that approval, so no worker starts. The issue routes the carried outcome as it routed the
    /// approval.
    /// </summary>
    private async Task CompleteCarriedAsync(
        StartingRun startingRun,
        ClaimedIssueDispatch claimed,
        PrepareOutcome.Prepared prepared,
        TrackerContext trackerContext,
        SuppliedReviewFacts reviewFacts,
        RecordedReviewVerdict carried,
        CancellationToken cancellationToken)
    {
        startingRun.RecordPreparedBase(prepared.Base, claimed.MonitoredRepositoryId);
        startingRun.RecordSuppliedOpenIssues(trackerContext);
        startingRun.RecordSuppliedReviewFacts(reviewFacts);
        CompletedRun completed = startingRun.CompleteCarried(carried);

        // An approval has no unmet criteria: every criterion was met, or could not be verified.
        await integrationEventDispatcher.DispatchAsync(
            [new ReviewRunCompleted(
                claimed.IssueId.Value,
                startingRun.Id,
                carried.Outcome,
                carried.ReviewedCommit,
                carried.PatchId,
                [.. carried.Findings.Where(finding => finding.Severity == ReviewSeverity.Blocking)],
                UnmetCriteria: [],
                carried.Tests.Assessment,
                DateTimeOffset.UtcNow,
                [.. carried.Findings.Where(finding => finding.Severity == ReviewSeverity.Advisory)],
                UnmetCriterionDetails: [],
                carried.Tests.Reason)],
            cancellationToken);
        await dbContext.TransitionAsync(startingRun, completed, domainEventDispatcher, cancellationToken);

        // No worker will read the prepared bundle.
        await orchestrator.DeleteHandOffVolumeAsync(startingRun.Id, cancellationToken);

        logger.LogInformation(
            "Worker run {WorkerRunId} carried the approval of run {CarriedRunId} to commit {ReviewedCommit} for issue #{IssueNumber}: the change is unchanged.",
            startingRun.Id,
            carried.CarriedFrom!.RunId,
            carried.ReviewedCommit,
            claimed.IssueNumber);
    }

    /// <summary>
    /// Starts a run for a finished issue it never claimed (a postmortem): reads the issue, builds the run's input from
    /// the issue's rows and its runs and the suggestions for its target, prepares a base bundle of the default branch and starts the restricted container.
    /// A failure fails the run only; the issue keeps its state.
    /// </summary>
    private async Task StartForFinishedIssueAsync(
        StartingRun startingRun,
        FinishedIssueDispatch finished,
        RunSourceToken sourceToken,
        CancellationToken cancellationToken)
    {
        WorkerRoleCatalog? catalog = roleCatalog.Current;
        RunModel runModel = new(startingRun.Demand, startingRun.Model ?? string.Empty, startingRun.Effort ?? string.Empty);

        Result<IssueContent> contentResult = await issueContentQueries.GetIssueContentAsync(
            finished.MonitoredRepositoryId,
            finished.IssueNumber,
            cancellationToken);

        if (contentResult is not Result<IssueContent>.Success { Value: { } issueContent })
        {
            await FailBeforeContainerAsync(
                startingRun,
                finished.IssueNumber,
                "reading the issue content failed",
                ((Result<IssueContent>.Failure)contentResult).Error,
                cancellationToken);
            return;
        }

        TrackerContext trackerContext = await trackerContextQueries.GetTrackerContextAsync(
            finished.MonitoredRepositoryId,
            finished.IssueNumber,
            issueContent,
            cancellationToken);

        PostmortemInput input = PostmortemInput.Build(
            finished,
            await issueRunFactQueries.GetIssueRunFactsAsync(finished.IssueId.Value, cancellationToken),
            await postmortemSuggestionQueries.GetPostmortemSuggestionsAsync(finished.MonitoredRepositoryId.Value, cancellationToken));

        RepositoryDispatchInfo? dispatchInfo = await repositoryDispatchQueries.GetDispatchInfoAsync(
            finished.MonitoredRepositoryId,
            cancellationToken);

        if (GitPatOf(dispatchInfo) is not { } gitPat)
        {
            await FailWithContainerErrorAsync(startingRun, finished.IssueNumber, EmptyGitPatError, cancellationToken);
            return;
        }

        long prepareStartedAt = Stopwatch.GetTimestamp();
        PrepareOutcome prepareOutcome = await publisher.PrepareAsync(
            new PrepareRequest(
                HandOffVolume.ForRun(startingRun.Id),
                finished.CloneUrl,
                gitPat,
                null,
                await settingsQueries.GetWorkerResourceLimitsAsync(cancellationToken),
                null),
            cancellationToken);
        startingRun.RecordPrepareDuration(Stopwatch.GetElapsedTime(prepareStartedAt));

        if (prepareOutcome is PrepareOutcome.Failed prepareFailure)
        {
            await FailPreparationAsync(startingRun, prepareFailure, dispatchInfo, finished.MonitoredRepositoryId, finished.IssueNumber, cancellationToken);
            return;
        }

        PrepareOutcome.Prepared prepared = (PrepareOutcome.Prepared)prepareOutcome;

        Result<WorkerContainerSpec> specResult = await BuildSpecAsync(
            startingRun,
            SpecSubject.Of(finished),
            catalog,
            issueContent,
            trackerContext,
            reviewPrompt: null,
            runModel,
            sourceToken,
            input.Text,
            await ReadIssueImagesAsync(SpecSubject.Of(finished), issueContent, trackerContext, cancellationToken),
            prepared.Base.DefaultBranchHead,
            checksRunByFoundry: false,
            cancellationToken);

        if (specResult is not Result<WorkerContainerSpec>.Success { Value: { } spec })
        {
            await FailWithContainerErrorAsync(
                startingRun,
                finished.IssueNumber,
                ((Result<WorkerContainerSpec>.Failure)specResult).Error,
                cancellationToken);
            return;
        }

        startingRun.RecordPreparedBase(prepared.Base, finished.MonitoredRepositoryId);
        startingRun.RecordSuppliedOpenIssues(trackerContext);
        startingRun.RecordSuppliedSpecHash(issueContent.SpecHash);
        startingRun.RecordSuppliedPostmortemFacts(input.Facts);
        startingRun.RecordSuppliedPostmortemSuggestions(input.Suggestions);

        await StartContainerAsync(startingRun, spec, branchName: null, finished.MonitoredRepositoryId, finished.IssueNumber, cancellationToken);
    }

    /// <summary>
    /// Starts a run that belongs to no issue (a retrospective): reads the audit's input, has the Publisher write it to the
    /// Hand-off volume with Foundry's source at the running commit when that can be read, and starts the restricted
    /// container. Without the source the run reads the packet only, and the reason goes to its audit.
    /// </summary>
    private async Task StartWithoutIssueAsync(
        StartingRun startingRun,
        Guid auditId,
        RunSourceToken sourceToken,
        CancellationToken cancellationToken)
    {
        if (await retrospectiveInputQueries.GetRetrospectiveInputAsync(auditId, cancellationToken) is not { } input)
        {
            await FailWithoutIssueAsync(startingRun, new FailureReason.ContainerError($"Audit {auditId} is not open."), cancellationToken);
            return;
        }

        AuditSource auditSource = await ResolveAuditSourceAsync(startingRun, input.Source, cancellationToken);

        if (auditSource is AuditSource.Failed sourceFailure)
        {
            await FailWithoutIssueAsync(startingRun, new FailureReason.ContainerError(sourceFailure.Error.Message), cancellationToken);
            return;
        }

        AuditSourceRequest? sourceRequest = (auditSource as AuditSource.Readable)?.Request;
        string? unavailableReason = (auditSource as AuditSource.Unavailable)?.Reason;
        WorkerResourceLimitsSnapshot limits = await settingsQueries.GetWorkerResourceLimitsAsync(cancellationToken);

        long prepareStartedAt = Stopwatch.GetTimestamp();
        AuditPrepareOutcome outcome = await publisher.PrepareAuditAsync(
            new AuditPrepareRequest(
                startingRun.Id,
                new AuditInputFiles.Retrospective(
                    input.PacketJson,
                    input.SuggestionsJson,
                    input.RepositoriesJson,
                    input.TrackRecordJson,
                    input.FrictionJson),
                sourceRequest,
                Target: null,
                limits),
            cancellationToken);
        startingRun.RecordPrepareDuration(Stopwatch.GetElapsedTime(prepareStartedAt));

        if (outcome is AuditPrepareOutcome.Failed failed)
        {
            await FailWithoutIssueAsync(startingRun, failed.Reason, cancellationToken);
            return;
        }

        AuditPrepareOutcome.Prepared prepared = (AuditPrepareOutcome.Prepared)outcome;
        if (prepared.CommitNotOnRemote)
        {
            unavailableReason = SourceUnavailableReasons.CommitNotOnRemote;
        }

        Result<WorkerContainerSpec> specResult = await BuildWithoutIssueSpecAsync(startingRun, prepared.Source, limits, cancellationToken);

        if (specResult is not Result<WorkerContainerSpec>.Success { Value: { } spec })
        {
            await FailWithoutIssueAsync(
                startingRun,
                new FailureReason.ContainerError(((Result<WorkerContainerSpec>.Failure)specResult).Error.Message),
                cancellationToken);
            return;
        }

        if (prepared.Source is { } source)
        {
            startingRun.RecordSuppliedSource(source);
        }

        Result<ContainerId> startResult = await orchestrator.StartAsync(spec, cancellationToken);

        if (startResult is not Result<ContainerId>.Success started)
        {
            await FailWithoutIssueAsync(
                startingRun,
                new FailureReason.ContainerError(((Result<ContainerId>.Failure)startResult).Error.Message),
                cancellationToken);
            return;
        }

        // Dispatched before the transition so the audit records its run in the same save.
        await integrationEventDispatcher.DispatchAsync(
            [new RetrospectiveRunStarted(auditId, startingRun.Id, prepared.Source?.Commit, unavailableReason, DateTimeOffset.UtcNow)],
            cancellationToken);
        ActiveRun activeRun = startingRun.Activate(started.Value, branchName: null, sourceRequest is null ? null : RepositoryOf(input.Source));
        await dbContext.TransitionAsync(startingRun, activeRun, domainEventDispatcher, cancellationToken);

        logger.LogInformation(
            "Worker run {WorkerRunId} started the retrospective for audit {AuditId} (source: {Source}).",
            startingRun.Id,
            auditId,
            prepared.Source?.Commit ?? unavailableReason);
    }

    /// <summary>
    /// Starts a vetting run (ADR 0144): reads the suggestion's current version and the dismissals, has the Publisher write
    /// them to the Hand-off volume with Foundry's source at the running commit and, when the suggestion targets a
    /// repository, that repository's default branch, and starts the restricted container. A source or target that cannot
    /// be read leaves the run without it, and the reason is recorded.
    /// </summary>
    private async Task StartVettingAsync(
        StartingRun startingRun,
        Guid suggestionId,
        Guid vettingId,
        CancellationToken cancellationToken)
    {
        if (await vettingInputQueries.GetVettingInputAsync(suggestionId, vettingId, cancellationToken) is not { } input)
        {
            await FailWithoutIssueAsync(
                startingRun,
                new FailureReason.ContainerError($"Suggestion {suggestionId} no longer awaits vetting request {vettingId}."),
                cancellationToken);
            return;
        }

        if (VettingSuggestionDocument.EvidenceIds(input.SuggestionJson) is not { } evidenceIds)
        {
            await FailWithoutIssueAsync(
                startingRun,
                new FailureReason.ContainerError($"The vetting input of suggestion {suggestionId} is not a suggestion document."),
                cancellationToken);
            return;
        }

        RetrospectiveSource foundrySource = await settingsQueries.GetFoundryRepositoryIdAsync(cancellationToken) switch
        {
            FoundryRepositorySetting.Monitored monitored => new RetrospectiveSource.Repository(monitored.RepositoryId),
            FoundryRepositorySetting.RepositoryRemoved => new RetrospectiveSource.Unavailable(SourceUnavailableReasons.RepositoryRemoved),
            _ => new RetrospectiveSource.Unavailable(SourceUnavailableReasons.RepositoryUnset),
        };
        AuditSource auditSource = await ResolveAuditSourceAsync(startingRun, foundrySource, cancellationToken);

        if (auditSource is AuditSource.Failed sourceFailure)
        {
            await FailWithoutIssueAsync(startingRun, new FailureReason.ContainerError(sourceFailure.Error.Message), cancellationToken);
            return;
        }

        AuditSourceRequest? sourceRequest = (auditSource as AuditSource.Readable)?.Request;
        string? sourceUnavailableReason = (auditSource as AuditSource.Unavailable)?.Reason;
        (AuditTargetRequest? targetRequest, string? targetUnavailableReason) =
            await ResolveVettingTargetAsync(input.TargetRepositoryId, cancellationToken);
        WorkerResourceLimitsSnapshot limits = await settingsQueries.GetWorkerResourceLimitsAsync(cancellationToken);

        long prepareStartedAt = Stopwatch.GetTimestamp();
        AuditPrepareOutcome outcome = await publisher.PrepareAuditAsync(
            new AuditPrepareRequest(
                startingRun.Id,
                new AuditInputFiles.Vetting(input.SuggestionJson, input.DismissalsJson),
                sourceRequest,
                targetRequest,
                limits),
            cancellationToken);
        startingRun.RecordPrepareDuration(Stopwatch.GetElapsedTime(prepareStartedAt));

        if (outcome is AuditPrepareOutcome.Failed failed)
        {
            await FailWithoutIssueAsync(startingRun, failed.Reason, cancellationToken);
            return;
        }

        AuditPrepareOutcome.Prepared prepared = (AuditPrepareOutcome.Prepared)outcome;
        if (prepared.CommitNotOnRemote)
        {
            sourceUnavailableReason = SourceUnavailableReasons.CommitNotOnRemote;
        }

        if (prepared.Target is AuditTarget.Unavailable unavailableTarget)
        {
            targetUnavailableReason = unavailableTarget.Reason;
        }

        Result<WorkerContainerSpec> specResult = await BuildWithoutIssueSpecAsync(startingRun, prepared.Source, limits, cancellationToken);

        if (specResult is not Result<WorkerContainerSpec>.Success { Value: { } spec })
        {
            await FailWithoutIssueAsync(
                startingRun,
                new FailureReason.ContainerError(((Result<WorkerContainerSpec>.Failure)specResult).Error.Message),
                cancellationToken);
            return;
        }

        if (prepared.Source is { } source)
        {
            startingRun.RecordSuppliedSource(source);
        }

        startingRun.RecordSuppliedEvidenceIds(evidenceIds);

        if (targetUnavailableReason is not null)
        {
            startingRun.RecordTargetUnavailable(targetUnavailableReason);
            logger.LogInformation(
                "Worker run {WorkerRunId} vets suggestion {SuggestionId} without its target repository: {Reason}.",
                startingRun.Id,
                suggestionId,
                targetUnavailableReason);
        }

        Result<ContainerId> startResult = await orchestrator.StartAsync(spec, cancellationToken);

        if (startResult is not Result<ContainerId>.Success started)
        {
            await FailWithoutIssueAsync(
                startingRun,
                new FailureReason.ContainerError(((Result<ContainerId>.Failure)startResult).Error.Message),
                cancellationToken);
            return;
        }

        ActiveRun activeRun = startingRun.Activate(started.Value, branchName: null, sourceRequest is null ? null : RepositoryOf(foundrySource));
        await dbContext.TransitionAsync(startingRun, activeRun, domainEventDispatcher, cancellationToken);

        logger.LogInformation(
            "Worker run {WorkerRunId} started vetting suggestion {SuggestionId} round {Round} (source: {Source}).",
            startingRun.Id,
            suggestionId,
            input.Round,
            prepared.Source?.Commit ?? sourceUnavailableReason);
    }

    /// <summary>
    /// The repository whose default branch a vetting run reads beside the source, or the reason it reads none: the
    /// repository was removed, or its account has no Git PAT. A suggestion that targets Foundry requests no target.
    /// </summary>
    private async Task<(AuditTargetRequest? Request, string? UnavailableReason)> ResolveVettingTargetAsync(
        Guid? targetRepositoryId,
        CancellationToken cancellationToken)
    {
        if (targetRepositoryId is not { } repositoryId)
        {
            return (null, null);
        }

        RepositoryDispatchInfo? dispatchInfo = await repositoryDispatchQueries.GetDispatchInfoAsync(
            MonitoredRepositoryId.From(repositoryId),
            cancellationToken);

        if (dispatchInfo is null)
        {
            return (null, VettingTargetUnavailableReasons.RepositoryRemoved);
        }

        return GitPatOf(dispatchInfo) is { } gitPat
            ? (new AuditTargetRequest(dispatchInfo.CloneUrl, gitPat), null)
            : (null, VettingTargetUnavailableReasons.NoGitPat);
    }

    private static MonitoredRepositoryId? RepositoryOf(RetrospectiveSource source) =>
        source is RetrospectiveSource.Repository repository ? MonitoredRepositoryId.From(repository.MonitoredRepositoryId) : null;

    /// <summary>What a retrospective reads besides its packet: the source, the reason it reads none, or why it cannot start.</summary>
    private abstract record AuditSource
    {
        public sealed record Readable(AuditSourceRequest Request) : AuditSource;

        public sealed record Unavailable(string Reason) : AuditSource;

        public sealed record Failed(Error Error) : AuditSource;
    }

    /// <summary>
    /// The source the retrospective reads: the Foundry repository at the commit of the running build. Returns the reason
    /// instead when the repository is unset or removed, or the build carries no commit. A set repository whose account
    /// has no Git PAT fails the run, as it fails every other run on that repository.
    /// </summary>
    private async Task<AuditSource> ResolveAuditSourceAsync(
        StartingRun startingRun,
        RetrospectiveSource source,
        CancellationToken cancellationToken)
    {
        if (source is RetrospectiveSource.Unavailable unavailable)
        {
            return new AuditSource.Unavailable(unavailable.Reason);
        }

        if (!CommitSha.TryFrom(startingRun.FoundryCommit, out CommitSha commit))
        {
            return new AuditSource.Unavailable(SourceUnavailableReasons.NoRunningCommit);
        }

        MonitoredRepositoryId repositoryId = RepositoryOf(source)!.Value;
        RepositoryDispatchInfo? dispatchInfo = await repositoryDispatchQueries.GetDispatchInfoAsync(repositoryId, cancellationToken);

        if (dispatchInfo is null)
        {
            return new AuditSource.Unavailable(SourceUnavailableReasons.RepositoryRemoved);
        }

        return GitPatOf(dispatchInfo) is { } gitPat
            ? new AuditSource.Readable(new AuditSourceRequest(dispatchInfo.CloneUrl, gitPat, commit))
            : new AuditSource.Failed(EmptyGitPatError);
    }

    private async Task FailWithoutIssueAsync(StartingRun startingRun, FailureReason reason, CancellationToken cancellationToken)
    {
        FailedRun failedRun = startingRun.Fail(reason);
        await dbContext.TransitionAsync(startingRun, failedRun, domainEventDispatcher, cancellationToken);

        logger.LogWarning(
            "Worker run {WorkerRunId} with no issue ({Role}) failed to start: {Error}",
            startingRun.Id,
            startingRun.Role.Name,
            reason.Summary);
    }

    /// <summary>
    /// The container spec of a run with no issue: the role's prompts as written (no issue to render), the audit folder as
    /// its only extra directory, and the source commit when the Publisher bundled one.
    /// </summary>
    private async Task<Result<WorkerContainerSpec>> BuildWithoutIssueSpecAsync(
        StartingRun startingRun,
        RetrospectiveSourceFacts? source,
        WorkerResourceLimitsSnapshot limits,
        CancellationToken cancellationToken)
    {
        if (roleCatalog.Current?.Content is not { } content || content.Find(startingRun.Role) is not { } role)
        {
            return Result<WorkerContainerSpec>.Fail(new Error(
                "Worker.RoleUnavailable",
                $"The worker role '{startingRun.Role.Name}' is not loaded: dispatch ran before the worker role catalog loaded."));
        }

        ClaudeCodeSettingsSnapshot claudeCode = await settingsQueries.GetClaudeCodeSettingsAsync(cancellationToken);
        Dictionary<string, string> envVars = new()
        {
            ["WORKER_PROMPT"] = role.TaskPromptTemplate,
            ["WORKER_ROLE"] = role.Role.Name,
            ["WORKER_CAPABILITY"] = role.Capability.ToName(),
            [CodeIntelligenceVariable] = role.Role.LoadsCodeIntelligence ? "true" : "false",
            ["CLAUDE_SETTINGS_JSON"] = WorkerSettingsBuilder.Build(claudeCode, startingRun.Model ?? string.Empty, startingRun.Effort ?? string.Empty),
            [RunSubjectVariable] = RunSubjectKindTokens.None,
        };

        if (role.Role.CarriesLanguageRules)
        {
            envVars[LanguageRulesVariable] = "on";
        }

        if (source is not null)
        {
            envVars[SourceCommitVariable] = source.Commit;
        }

        string? authMode = await credentialQueries.GetAuthModeAsync(cancellationToken);
        (string Key, string Value)? authVar = authMode == "OAuth" ? null : await credentialQueries.GetAuthEnvironmentVariableAsync(cancellationToken);

        if (authMode is null || (authMode != "OAuth" && authVar is null))
        {
            return Result<WorkerContainerSpec>.Fail(
                new Error("Worker.NoAuthConfigured", "No authentication credential configured. Configure an API key or OAuth token in Settings."));
        }

        List<VolumeMount> volumeMounts =
        [
            new VolumeMount(WorkerVolumeNames.HandOffVolumeName(startingRun.Id), WorkerVolumeNames.HandOffContainerPath),
        ];

        if (authVar is { } apiKey)
        {
            envVars[apiKey.Key] = apiKey.Value;
        }
        else
        {
            await orchestrator.EnsureCredentialVolumeAsync(cancellationToken);
            volumeMounts.Add(new VolumeMount(CredentialVolume.VolumeName, CredentialVolume.ContainerPath));
            envVars[CredentialVolume.SecureStorageDirEnvVar] = CredentialVolume.ContainerPath;
        }

        return Result<WorkerContainerSpec>.Ok(WorkerHardeningSpec.Apply(new(
            await settingsQueries.GetWorkerImageTagAsync(cancellationToken),
            envVars,
            new Dictionary<string, string> { ["foundry.worker-run-id"] = startingRun.Id.Value.ToString() },
            ["/entrypoint.sh"])
        {
            MemoryLimitMb = limits.MemoryLimitMb,
            CpuLimit = limits.CpuLimit,
            PidsLimit = limits.PidsLimit,
            VolumeMounts = volumeMounts,
            Files = SystemPromptInput.Files(SystemPromptBuilder.BuildWithoutIssue(role.SystemPromptTemplate)),
        }));
    }

    /// <summary>What a run's container spec reads about the issue it runs for, from its claim or its finished issue.</summary>
    private sealed record SpecSubject(
        int IssueNumber,
        Uri CloneUrl,
        MonitoredRepositoryId MonitoredRepositoryId,
        BranchName? BranchName,
        IReadOnlyList<Clarification> Clarifications,
        ClaimedIssueDispatch? Claim)
    {
        public static SpecSubject Of(ClaimedIssueDispatch claimed) =>
            new(claimed.IssueNumber, claimed.CloneUrl, claimed.MonitoredRepositoryId, claimed.BranchName, claimed.Clarifications ?? [], claimed);

        public static SpecSubject Of(FinishedIssueDispatch finished) =>
            new(finished.IssueNumber, finished.CloneUrl, finished.MonitoredRepositoryId, BranchName: null, finished.Clarifications, Claim: null);
    }

    /// <summary>
    /// Fails a run whose base could not be prepared, whatever its subject: an unreachable provider pauses dispatch to its
    /// host, and a refused or rejected token is reported to Monitoring.
    /// </summary>
    private async Task FailPreparationAsync(
        StartingRun startingRun,
        PrepareOutcome.Failed prepareFailure,
        RepositoryDispatchInfo? dispatchInfo,
        MonitoredRepositoryId monitoredRepositoryId,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        // Staged before the transition so the host pause commits in the run's failure save.
        string? pausedHost = prepareFailure.Reason is FailureReason.ProviderUnreachable && dispatchInfo is not null
            ? await StageHostPauseAsync(dispatchInfo.Host, cancellationToken)
            : null;

        // Dispatched before the transition so Monitoring's re-probe, or its token confirmation, commits in the
        // run's failure save (ADR 0054).
        if (prepareFailure.Reason is FailureReason.AccessRefused)
        {
            await integrationEventDispatcher.DispatchAsync(
                [new WorkerRunAccessRefused(startingRun.Id, monitoredRepositoryId.Value)],
                cancellationToken);
        }

        if (prepareFailure.Reason is FailureReason.TokenRejected)
        {
            await integrationEventDispatcher.DispatchAsync(
                [new WorkerRunTokenRejected(startingRun.Id, monitoredRepositoryId.Value)],
                cancellationToken);
        }

        FailedRun failedRun = startingRun.Fail(prepareFailure.Reason);
        await dbContext.TransitionAsync(startingRun, failedRun, domainEventDispatcher, cancellationToken);

        logger.LogWarning(
            "Worker run {WorkerRunId} aborted for issue #{IssueNumber}: preparing the run's base failed: {Error}",
            startingRun.Id,
            issueNumber,
            prepareFailure.Reason.Summary);

        if (pausedHost is not null)
        {
            logger.LogWarning(
                "Dispatch to {Host} is paused: its provider is unreachable. A probe re-checks it and resumes dispatch.",
                pausedHost);
            await HostPauseBroadcast.SendAsync(broadcaster, hostPaused: true, logger, cancellationToken);
        }
    }

    private async Task StartContainerAsync(
        StartingRun startingRun,
        WorkerContainerSpec spec,
        BranchName? branchName,
        MonitoredRepositoryId monitoredRepositoryId,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        Result<ContainerId> startResult = await orchestrator.StartAsync(spec, cancellationToken);

        if (startResult is Result<ContainerId>.Success success)
        {
            if (startingRun.Role == WorkerRole.Postmortem)
            {
                // Dispatched before the transition so it commits in the same save.
                await integrationEventDispatcher.DispatchAsync(
                    [new PostmortemRunStarted(startingRun.SubjectIssueId.Value, startingRun.Id, DateTimeOffset.UtcNow)],
                    cancellationToken);
            }

            ActiveRun activeRun = startingRun.Activate(success.Value, branchName, monitoredRepositoryId);
            await dbContext.TransitionAsync(startingRun, activeRun, domainEventDispatcher, cancellationToken);

            logger.LogDebug(
                "Worker run {WorkerRunId} started for issue #{IssueNumber} (container: {ContainerId}).",
                startingRun.Id,
                issueNumber,
                success.Value.Value);
            return;
        }

        Error startError = ((Result<ContainerId>.Failure)startResult).Error;
        FailedRun failedRun = startingRun.Fail(new FailureReason.ContainerError(startError.Message));
        await dbContext.TransitionAsync(startingRun, failedRun, domainEventDispatcher, cancellationToken);

        logger.LogWarning(
            "Worker run {WorkerRunId} failed to start for issue #{IssueNumber}: {Error}",
            startingRun.Id,
            issueNumber,
            startError.Message);
    }

    private async Task FailBeforeContainerAsync(
        StartingRun startingRun,
        int issueNumber,
        string step,
        Error error,
        CancellationToken cancellationToken)
    {
        // No host pause: its probe runs git ls-remote, which can succeed while the provider's API is failing.
        FailureReason reason = error.Kind is ErrorKind.Transient
            ? new FailureReason.ProviderUnreachable(error.Message)
            : new FailureReason.ProviderError(error.Message);
        FailedRun failedRun = startingRun.Fail(reason);
        await dbContext.TransitionAsync(startingRun, failedRun, domainEventDispatcher, cancellationToken);

        logger.LogWarning(
            "Worker run {WorkerRunId} aborted for issue #{IssueNumber}: {Step}: {Error}",
            startingRun.Id,
            issueNumber,
            step,
            error.Message);
    }

    private async Task FailWithContainerErrorAsync(
        StartingRun startingRun,
        int issueNumber,
        Error error,
        CancellationToken cancellationToken)
    {
        FailedRun failedRun = startingRun.Fail(new FailureReason.ContainerError(error.Message));
        await dbContext.TransitionAsync(startingRun, failedRun, domainEventDispatcher, cancellationToken);

        logger.LogWarning(
            "Worker run {WorkerRunId} aborted for issue #{IssueNumber}: {Error}",
            startingRun.Id,
            issueNumber,
            error.Message);
    }

    // Images are downloaded at dispatch and never stored, so every run downloads those of the texts it renders again.
    // A download that fails is named beside its text; it never stops the run.
    private async Task<IssueImages> ReadIssueImagesAsync(
        SpecSubject subject,
        IssueContent issueContent,
        TrackerContext trackerContext,
        CancellationToken cancellationToken)
    {
        (IReadOnlyList<ReviewComment> trigger, string directory) = subject.Claim?.Context switch
        {
            DispatchContext.Revision { Trigger: RevisionTrigger.ReviewFeedback feedback } =>
                (feedback.Comments, IssueImages.RevisionDirectory),
            DispatchContext.Review => ([], IssueImages.ReviewDirectory),
            _ => ([], IssueImages.RevisionDirectory),
        };

        IReadOnlyList<string> links = IssueImages.LinksIn(
            IssueImageTexts(trigger, issueContent, subject.Clarifications, trackerContext));
        if (links.Count == 0)
        {
            return IssueImages.None;
        }

        Result<IReadOnlyList<IssueImageDownload>> result;
        try
        {
            result = await reviewImageQueries.DownloadIssueImagesAsync(subject.MonitoredRepositoryId, links, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Downloading the issue images for issue #{IssueNumber} threw; the prompt names them as not fetched.",
                subject.IssueNumber);
            return IssueImages.Unfetched(links, "the provider could not be reached");
        }

        switch (result)
        {
            case Result<IReadOnlyList<IssueImageDownload>>.Failure failure:
                logger.LogWarning(
                    "Could not download the issue images for issue #{IssueNumber}; the prompt names them as not fetched: {Error}",
                    subject.IssueNumber,
                    failure.Error.Message);
                return IssueImages.Unfetched(links, failure.Error.Message);
            case Result<IReadOnlyList<IssueImageDownload>>.Success success:
                return IssueImages.From(success.Value, directory);
            default:
                throw new UnreachableException();
        }
    }

    // The per-run download cap keeps the first uploads in this order, so the texts a run acts on come first: the
    // revision's own review feedback, the issue body, the clarification inputs and the thread newest first, then the
    // Referenced Issue bodies as the prompt renders them, cut at their cap.
    private static IEnumerable<string> IssueImageTexts(
        IReadOnlyList<ReviewComment> trigger,
        IssueContent issueContent,
        IReadOnlyList<Clarification> clarifications,
        TrackerContext trackerContext) =>
        trigger.Select(comment => comment.Body)
            .Append(issueContent.Body)
            .Concat(clarifications.Reverse().SelectMany(ClarificationInputTexts))
            .Concat(issueContent.Comments.Reverse().Select(comment => comment.Body))
            .Concat(trackerContext.ReferencedIssues.Select(
                referenced => SystemPromptBuilder.CapReferencedIssueBody(referenced.Body)));

    private static IEnumerable<string> ClarificationInputTexts(Clarification round) => round switch
    {
        Clarification.Asked { Input: { } input } => input.Parts.OfType<InputPart.Comments>().Select(part => part.Text),
        Clarification.Requested requested => requested.Comments.Select(comment => comment.Body),
        _ => [],
    };

    // Logs are read at dispatch rather than stored with the trigger, so log text never reaches the database. A log
    // that cannot be read leaves its check listed without one: a missing log never blocks a revision. The pipeline's
    // test report replaces a job's log-scanned tests when it names failed tests for that job.
    private async Task<(IReadOnlyList<FailingJobLog> Logs, CiTestReport TestReport)> ReadFailingJobEvidenceAsync(
        ClaimedIssueDispatch claimed,
        CancellationToken cancellationToken)
    {
        if (claimed.Context is not DispatchContext.Revision { Trigger: RevisionTrigger.FailedChecks failedChecks })
        {
            return ([], new CiTestReport.NotApplicable());
        }

        if (failedChecks.FailingChecks.Any(check => check.Name == ChecksScript.Path))
        {
            return (await ReadChecksRunLogAsync(claimed, failedChecks, cancellationToken), new CiTestReport.NotApplicable());
        }

        IReadOnlyList<FailingJobLog> logs = await ReadFailingJobLogsAsync(claimed, failedChecks, cancellationToken);
        CiTestReport testReport = await ReadFailingTestReportAsync(claimed, failedChecks, cancellationToken);
        return ([.. logs.Select(log => log.WithTestsFrom(testReport))], testReport);
    }

    // A verdict of Foundry's own Checks Run (ADR 0146) has no CI job: its log is the stored tail of the run of the head
    // the verdict was read on. A run that cannot be found leaves the check listed without a log.
    private async Task<IReadOnlyList<FailingJobLog>> ReadChecksRunLogAsync(
        ClaimedIssueDispatch claimed,
        RevisionTrigger.FailedChecks failedChecks,
        CancellationToken cancellationToken)
    {
        if (failedChecks.HeadSha is not { } headSha)
        {
            return [];
        }

        ChecksRunSnapshot? run = await checksRunQueries.FindAsync(claimed.MonitoredRepositoryId, headSha, cancellationToken);
        if (run?.State is not ChecksRunState.Finished finished)
        {
            logger.LogWarning(
                "No finished checks run of {HeadSha} for issue #{IssueNumber}; listing its checks without a log.",
                headSha,
                claimed.IssueNumber);
            return [];
        }

        return [new FailingJobLog(ChecksScript.Path, finished.LogTail, Encoding.UTF8.GetByteCount(finished.LogTail), [], [])];
    }

    // A report that cannot be read is logged and the revision proceeds on the log-scanned tests. A failure to reach
    // the provider at all leaves the provider unknown, so it answers NotApplicable and the prompt says nothing.
    private async Task<CiTestReport> ReadFailingTestReportAsync(
        ClaimedIssueDispatch claimed,
        RevisionTrigger.FailedChecks failedChecks,
        CancellationToken cancellationToken)
    {
        Result<CiTestReport> result;
        try
        {
            result = await failingJobLogQueries.GetFailingTestReportAsync(
                claimed.MonitoredRepositoryId,
                failedChecks.FailingChecks,
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Reading the test report for issue #{IssueNumber} threw; listing the failed tests the job logs name.",
                claimed.IssueNumber);
            return new CiTestReport.NotApplicable();
        }

        switch (result)
        {
            case Result<CiTestReport>.Failure failure:
                logger.LogWarning(
                    "Could not read the test report for issue #{IssueNumber}; listing the failed tests the job logs name: {Error}",
                    claimed.IssueNumber,
                    failure.Error.Message);
                return new CiTestReport.NotApplicable();
            case Result<CiTestReport>.Success { Value: CiTestReport.Unreadable unreadable }:
                logger.LogWarning(
                    "Could not read the test report for issue #{IssueNumber}; listing the failed tests the job logs name: {Reason}",
                    claimed.IssueNumber,
                    unreadable.Reason);
                return unreadable;
            case Result<CiTestReport>.Success success:
                return success.Value;
            default:
                throw new UnreachableException();
        }
    }

    private async Task<IReadOnlyList<FailingJobLog>> ReadFailingJobLogsAsync(
        ClaimedIssueDispatch claimed,
        RevisionTrigger.FailedChecks failedChecks,
        CancellationToken cancellationToken)
    {
        List<FailingJobLog> logs = [];
        foreach (FailingCheck check in failedChecks.FailingChecks)
        {
            Result<CiJobLog> result;
            try
            {
                result = await failingJobLogQueries.GetFailingJobLogAsync(
                    claimed.MonitoredRepositoryId,
                    check,
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(
                    ex,
                    "Reading the log of failing check {CheckName} for issue #{IssueNumber} threw; listing it without a log.",
                    check.Name,
                    claimed.IssueNumber);
                continue;
            }

            if (result is Result<CiJobLog>.Success { Value: CiJobLog.Available available })
            {
                logs.Add(new FailingJobLog(
                    check.Name,
                    available.Text,
                    available.Length,
                    available.FailureExcerpt,
                    available.FailedTests));
            }
            else if (result is Result<CiJobLog>.Failure failure)
            {
                logger.LogWarning(
                    "Could not read the log of failing check {CheckName} for issue #{IssueNumber}; listing it without a log: {Error}",
                    check.Name,
                    claimed.IssueNumber,
                    failure.Error.Message);
            }
        }

        return logs;
    }

    // Only a change to a Dependency Manifest is scanned. A scan that cannot run, or throws, fails its tools rather than
    // the run: the review still starts, and its approval goes to a person.
    private async Task<DependencyScanFacts> ScanDependenciesAsync(
        StartingRun startingRun,
        ClaimedIssueDispatch claimed,
        PrepareOutcome.Prepared prepared,
        SuppliedReviewFacts reviewFacts,
        RunSourceToken sourceToken,
        CancellationToken cancellationToken)
    {
        if (!DependencyManifestClassifier.ContainsManifest(reviewFacts.ClassifiedPaths))
        {
            return DependencyScanFacts.Unchanged();
        }

        long scanStartedAt = Stopwatch.GetTimestamp();
        try
        {
            DependencyScanRequest request = new(
                startingRun.Id,
                await settingsQueries.GetWorkerImageTagAsync(cancellationToken),
                reviewFacts.ReviewedCommit,
                prepared.Base.DefaultBranchHead,
                await settingsQueries.GetWorkerResourceLimitsAsync(cancellationToken),
                await hostEntryResolver.ResolveAsync(cancellationToken),
                await repositoryDispatchQueries.GetWorkerNuGetConfigAsync(claimed.MonitoredRepositoryId, sourceToken.Value, cancellationToken),
                sourceToken);

            return await dependencyScanner.ScanAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Worker run {WorkerRunId} for issue #{IssueNumber} could not scan its dependencies; the review proceeds with the scan failed.",
                startingRun.Id,
                claimed.IssueNumber);
            return DependencyScanFacts.Failed(ScanFailureReason.ToolError);
        }
        finally
        {
            startingRun.RecordDependencyScanDuration(Stopwatch.GetElapsedTime(scanStartedAt));
        }
    }

    // A revision on failed checks already reads the failing jobs' logs, so only the other revisions read the pipeline
    // again, at the pull request's current head (ADR 0143).
    private async Task<PipelineInput?> ReadRevisionPipelineAsync(
        StartingRun startingRun,
        ClaimedIssueDispatch? claimed,
        CancellationToken cancellationToken)
    {
        if (claimed?.Context is not DispatchContext.Revision { Trigger: not RevisionTrigger.FailedChecks } revision)
        {
            return null;
        }

        PipelineFacts pipeline = await ReadPipelineAsync(startingRun, claimed, revision.PullRequestUrl, headCommit: null, cancellationToken);
        return PipelineInput.From(pipeline, PipelineInput.RevisionDirectory);
    }

    private static IReadOnlyList<ContainerFile> PipelineFilesOf(ReviewPromptInput? reviewPrompt, PipelineInput? revisionPipeline) =>
        reviewPrompt?.Facts.Pipeline is { } reviewPipeline
            ? PipelineInput.From(reviewPipeline, PipelineInput.ReviewDirectory).Files
            : revisionPipeline?.Files ?? [];

    // A run needs the pipeline only for criteria about it, so a failed read is stated in its input and the run proceeds
    // rather than failing (ADR 0143).
    private async Task<PipelineFacts> ReadPipelineAsync(
        StartingRun startingRun,
        ClaimedIssueDispatch claimed,
        string pullRequestUrl,
        CommitSha? headCommit,
        CancellationToken cancellationToken)
    {
        Result<PipelineResults> result;
        try
        {
            result = await pipelineResultQueries.GetPipelineResultsAsync(
                claimed.MonitoredRepositoryId,
                pullRequestUrl,
                headCommit?.Value,
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Worker run {WorkerRunId} for issue #{IssueNumber} could not read the CI pipeline; the run proceeds without it.",
                startingRun.Id,
                claimed.IssueNumber);
            return new PipelineFacts.Unreadable("the provider could not be reached");
        }

        if (result is Result<PipelineResults>.Failure failure)
        {
            logger.LogWarning(
                "Worker run {WorkerRunId} for issue #{IssueNumber} could not read the CI pipeline; the run proceeds without it: {Error}",
                startingRun.Id,
                claimed.IssueNumber,
                failure.Error.Message);
            return new PipelineFacts.Unreadable(failure.Error.Message);
        }

        PipelineResults pipeline = ((Result<PipelineResults>.Success)result).Value;

        return CommitSha.TryFrom(pipeline.CommitSha, out CommitSha commit)
            ? new PipelineFacts.Read(
                pipeline.Url,
                commit,
                [.. pipeline.Jobs.Select(job => new PipelineJob(job.Name, job.Status, job.Url, JobLogOf(job.Log)))])
            : new PipelineFacts.Unreadable($"the provider named the pipeline's commit '{pipeline.CommitSha}', which is not a commit SHA");
    }

    private static PipelineJobLog JobLogOf(PipelineJobLogResult log) => log switch
    {
        PipelineJobLogResult.Excerpt excerpt => new PipelineJobLog.Excerpt(excerpt.Text),
        PipelineJobLogResult.OmittedByCap => new PipelineJobLog.OmittedByCap(),
        _ => new PipelineJobLog.Unreadable(),
    };

    // Most reviews need no description, so a failed read leaves the review running with the description marked
    // unreadable rather than failing it.
    private async Task<LivePullRequestBody> ReadPullRequestDescriptionAsync(
        StartingRun startingRun,
        ClaimedIssueDispatch claimed,
        PullRequestUrl pullRequestUrl,
        CancellationToken cancellationToken)
    {
        Result<string> result;
        try
        {
            result = await issueContentQueries.GetPullRequestDescriptionAsync(
                claimed.MonitoredRepositoryId,
                pullRequestUrl.Value,
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Worker run {WorkerRunId} for issue #{IssueNumber} could not read the pull request description; "
                + "the review proceeds without it.",
                startingRun.Id,
                claimed.IssueNumber);
            return new LivePullRequestBody.Unreadable();
        }

        if (result is Result<string>.Success success)
        {
            return new LivePullRequestBody.Read(success.Value);
        }

        logger.LogWarning(
            "Worker run {WorkerRunId} for issue #{IssueNumber} could not read the pull request description; "
            + "the review proceeds without it: {Error}",
            startingRun.Id,
            claimed.IssueNumber,
            ((Result<string>.Failure)result).Error.Message);

        return new LivePullRequestBody.Unreadable();
    }

    // Resolved at use time rather than carried on the event: outbox payloads are plaintext, the stored token is not.
    private static string? GitPatOf(RepositoryDispatchInfo? dispatchInfo) =>
        dispatchInfo?.AccountToken is { Length: > 0 } gitPat ? gitPat : null;

    /// <summary>
    /// Pauses <paramref name="host"/> on the tracked settings, unsaved. Returns the host when this added its pause;
    /// <see langword="null"/> when it was already paused (its backoff is left alone) or no dispatch pause row exists.
    /// </summary>
    private async Task<string?> StageHostPauseAsync(string host, CancellationToken cancellationToken)
    {
        bool added = await HostPauseStaging.StageAsync(dbContext, host, DateTimeOffset.UtcNow, logger, cancellationToken);
        return added ? host : null;
    }

    // The issue's latest attached Screenshot Set is what Publish last kept in the screenshot volume. It is listed only
    // when that volume exists, so the prompt never names files the run cannot read. The set is a JSON column, so the
    // issue's runs are filtered in memory.
    private async Task<IReadOnlyList<ListedScreenshot>> ReadMountableScreenshotsAsync(IssueId issueId, CancellationToken cancellationToken)
    {
        List<WorkerRun> runs = await dbContext.Set<WorkerRun>()
            .AsNoTracking()
            .Where(run => run.IssueId == issueId)
            .ToListAsync(cancellationToken);

        List<ListedScreenshot> latest = runs
            .OrderByDescending(run => run.CreatedAt)
            .Select(run => run.Screenshots
                .OfType<Screenshot.Attached>()
                .Select(attached => new ListedScreenshot(attached.File, attached.Caption))
                .ToList())
            .FirstOrDefault(attached => attached.Count > 0) ?? [];

        if (latest.Count == 0 || !await orchestrator.ScreenshotsVolumeExistsAsync(issueId, cancellationToken))
        {
            return [];
        }

        return latest;
    }

    // A revision run may replace the pull request description, so it is shown what the issue's newest run with a stored
    // draft wrote. A draft that fails validation shows nothing, as the publisher would not have used it either. The draft
    // is a JSON column, so the issue's runs are filtered in memory.
    private async Task<PullRequestDescription?> ReadPreviousDescriptionAsync(
        ClaimedIssueDispatch? claimed,
        CancellationToken cancellationToken)
    {
        if (claimed?.Context is not DispatchContext.Revision)
        {
            return null;
        }

        List<WorkerRun> runs = await dbContext.Set<WorkerRun>()
            .AsNoTracking()
            .Where(run => run.IssueId == claimed.IssueId)
            .ToListAsync(cancellationToken);

        RunPullRequestDescription? draft = runs
            .OrderByDescending(run => run.CreatedAt)
            .Select(StoredDescriptionDraft)
            .FirstOrDefault(stored => stored is not null);

        return PullRequestDescription.TryCreate(draft);
    }

    // The issue keeps only the paths the gate reverted since the last person-started round; why each was reverted is on
    // the newest of the issue's runs whose publish reverted it. RevertedFiles is a JSON column, so the runs are filtered
    // in memory.
    private async Task<IReadOnlyList<RevertedFile>> ReadGateRevertedFilesAsync(
        ClaimedIssueDispatch? claimed,
        CancellationToken cancellationToken)
    {
        if (claimed?.Context is not DispatchContext.Revision || claimed.GateRevertedPaths is not { Count: > 0 } paths)
        {
            return [];
        }

        List<WorkerRun> runs = await dbContext.Set<WorkerRun>()
            .AsNoTracking()
            .Where(run => run.IssueId == claimed.IssueId)
            .ToListAsync(cancellationToken);
        List<WorkerRun> newestFirst = [.. runs.OrderByDescending(run => run.CreatedAt)];

        return
        [
            .. paths
                .Select(path => newestFirst
                    .SelectMany(run => run.RevertedFiles)
                    .FirstOrDefault(file => string.Equals(file.Path, path, StringComparison.Ordinal)))
                .OfType<RevertedFile>(),
        ];
    }

    private static RunPullRequestDescription? StoredDescriptionDraft(WorkerRun run) => run switch
    {
        UnpublishedRun unpublished => unpublished.PullRequestDescriptionDraft,
        CompletedRun completed => completed.PullRequestDescriptionDraft,
        FailedRun failed => failed.PullRequestDescriptionDraft,
        _ => null,
    };

    // A Continuation or Revision resumes the branch's earlier work, so its branch goes into the base bundle. A Fresh
    // run creates its branch from the default branch, and a restricted run gets no branch at all.
    private static BranchName? RunBranchToPrepare(ClaimedIssueDispatch claimed, bool restricted) =>
        !restricted && claimed.Context is DispatchContext.Continuation or DispatchContext.Revision ? claimed.BranchName : null;

    private async Task<Result<WorkerContainerSpec>> BuildSpecAsync(
        StartingRun startingRun,
        SpecSubject subject,
        WorkerRoleCatalog? catalog,
        IssueContent issueContent,
        TrackerContext trackerContext,
        ReviewPromptInput? reviewPrompt,
        RunModel runModel,
        RunSourceToken sourceToken,
        string? postmortemInput,
        IssueImages commentImages,
        CommitSha defaultBranchHead,
        bool checksRunByFoundry,
        CancellationToken cancellationToken)
    {
        if (catalog?.Content is not { } content || content.Find(startingRun.Role) is not { } role)
        {
            return Result<WorkerContainerSpec>.Fail(new Error(
                "Worker.RoleUnavailable",
                $"The worker role '{startingRun.Role.Name}' is not loaded: dispatch ran before the worker role catalog loaded. Retry the issue."));
        }

        int timeoutMinutes = await settingsQueries.GetTimeoutMinutesAsync(cancellationToken);
        Toolchain toolchain = await dbContext.GetRecordedToolchainAsync(catalog.Image.ImageId, cancellationToken);
        string imageTag = await settingsQueries.GetWorkerImageTagAsync(cancellationToken);
        ClaudeCodeSettingsSnapshot claudeCode = await settingsQueries.GetClaudeCodeSettingsAsync(cancellationToken);
        WorkerResourceLimitsSnapshot limits = await settingsQueries.GetWorkerResourceLimitsAsync(cancellationToken);
        (IReadOnlyList<FailingJobLog> failingJobLogs, CiTestReport testReport) = subject.Claim is null
            ? ([], new CiTestReport.NotApplicable())
            : await ReadFailingJobEvidenceAsync(subject.Claim, cancellationToken);
        PipelineInput? revisionPipeline = await ReadRevisionPipelineAsync(startingRun, subject.Claim, cancellationToken);

        bool restricted = role.Capability == WorkerCapability.Restricted;
        PullRequestDescription? previousDescription = restricted
            ? null
            : await ReadPreviousDescriptionAsync(subject.Claim, cancellationToken);
        IReadOnlyList<RevertedFile> revertedFiles = restricted
            ? []
            : await ReadGateRevertedFilesAsync(subject.Claim, cancellationToken);

        // Nested Docker is an operator switch (ADR 0110) that only a profile able to run commands can use (ADR 0098).
        bool nestedDocker = role.Capability.UsesDocker()
            && await settingsQueries.GetNestedDockerEnabledAsync(cancellationToken);

        ScreenshotRequirement screenshots = subject.Claim?.Screenshots ?? ScreenshotRequirement.None;

        Result<string> systemPromptResult = restricted
            ? SystemPromptBuilder.BuildRestricted(
                principles: content.PrinciplesFor(role.Role),
                issueNumber: subject.IssueNumber,
                systemPromptTemplate: role.SystemPromptTemplate,
                issueContent,
                toolchain,
                subject.Clarifications,
                trackerContext: trackerContext,
                review: reviewPrompt,
                decisionRule: content.DecisionRuleFor(role.Role),
                postmortemInput: postmortemInput,
                commentImages: commentImages)
            : SystemPromptBuilder.Build(
                principles: content.PrinciplesFor(role.Role),
                issueNumber: subject.IssueNumber,
                systemPromptTemplate: role.SystemPromptTemplate,
                subject.Claim?.Context ?? throw new InvalidOperationException("Only a claimed run runs with full capability."),
                issueContent,
                timeoutMinutes,
                toolchain,
                defaultBranchHead,
                failingJobLogs,
                subject.Clarifications,
                trackerContext: trackerContext,
                decisionRule: content.DecisionRuleFor(role.Role),
                screenshots: screenshots,
                testReport: testReport,
                commentImages: commentImages,
                pipeline: revisionPipeline,
                previousDescription: previousDescription,
                revertedFiles: revertedFiles,
                checksRunByFoundry: checksRunByFoundry);

        if (systemPromptResult is not Result<string>.Success systemPromptSuccess)
        {
            return Result<WorkerContainerSpec>.Fail(((Result<string>.Failure)systemPromptResult).Error);
        }

        // The run owes a screenshot set exactly when its prompt asked for one; publishing warns when none arrived.
        if (!restricted && subject.Claim is { } claim)
        {
            startingRun.RecordScreenshotRequirement(
                SystemPromptBuilder.OwesScreenshots(toolchain, claim.Context, screenshots)
                    ? ScreenshotRequirement.Required
                    : ScreenshotRequirement.None);
        }

        string systemPrompt = systemPromptSuccess.Value;

        string workerPrompt = role.TaskPromptTemplate
            .Replace(RolePromptPlaceholders.IssueNumber, subject.IssueNumber.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        string? authMode = await credentialQueries.GetAuthModeAsync(cancellationToken);

        if (authMode is null)
        {
            return Result<WorkerContainerSpec>.Fail(
                new Error("Worker.NoAuthConfigured", "No authentication credential configured. Configure an API key or OAuth token in Settings."));
        }

        bool isOAuthMode = authMode == "OAuth";

        (string Key, string Value)? authVar = isOAuthMode
            ? null
            : await credentialQueries.GetAuthEnvironmentVariableAsync(cancellationToken);

        if (!isOAuthMode && authVar is null)
        {
            return Result<WorkerContainerSpec>.Fail(
                new Error("Worker.NoAuthConfigured", "No authentication credential configured. Configure an API key or OAuth token in Settings."));
        }

        Dictionary<string, string> envVars = new()
        {
            ["CLONE_URL"] = subject.CloneUrl.ToString(),
            ["ISSUE_NUMBER"] = subject.IssueNumber.ToString(CultureInfo.InvariantCulture),
            ["WORKER_PROMPT"] = workerPrompt,
            ["WORKER_ROLE"] = role.Role.Name,
            ["WORKER_CAPABILITY"] = role.Capability.ToName(),
            [CodeIntelligenceVariable] = role.Role.LoadsCodeIntelligence ? "true" : "false",
            ["CLAUDE_SETTINGS_JSON"] = WorkerSettingsBuilder.Build(claudeCode, runModel.Model, runModel.Effort),
        };

        if (role.Role.CarriesLanguageRules)
        {
            envVars[LanguageRulesVariable] = "on";
        }

        if (nestedDocker)
        {
            envVars["FOUNDRY_NESTED_DOCKER"] = "1";
        }

        // A repository with Package Sources restores them through the Package Source Proxy (ADR 0112); the entrypoint
        // writes this config and points RestoreConfigFile at it. Base64 keeps the XML one env line. The entrypoint
        // requests the proxy URL before Claude starts and fails the bootstrap when it gets no answer, so a run never
        // writes code it cannot restore.
        if (await repositoryDispatchQueries.GetWorkerNuGetConfigAsync(subject.MonitoredRepositoryId, sourceToken.Value, cancellationToken) is { } nuGetConfig)
        {
            envVars[NuGetConfigVariable] = Convert.ToBase64String(Encoding.UTF8.GetBytes(nuGetConfig.Xml));
            envVars[PackageProxyUrlVariable] = nuGetConfig.ProxyBaseUrl.AbsoluteUri;
        }

        // A restricted run gets no branch.
        if (!restricted && subject.BranchName is { } branchName)
        {
            envVars["BRANCH_NAME"] = branchName.Value;
        }

        // The entrypoint checks the reviewed commit out read-only; the Publisher already bundled it (ADR 0114).
        if (reviewPrompt is not null)
        {
            envVars[ReviewDispatch.ReviewCommitVariable] = reviewPrompt.Facts.ReviewedCommit.Value;
        }

        // The worker clones the base bundle from the Hand-off volume and leaves its Run bundle there (ADR 0100). It holds
        // no provider credential, so the Publisher, not the worker, pushes that bundle.
        List<VolumeMount> volumeMounts =
        [
            new VolumeMount(WorkerVolumeNames.HandOffVolumeName(startingRun.Id), WorkerVolumeNames.HandOffContainerPath),
        ];

        if (reviewPrompt is { Screenshots.Count: > 0 } && subject.Claim is { } reviewClaim)
        {
            volumeMounts.Add(new VolumeMount(
                WorkerVolumeNames.ScreenshotsVolumeName(reviewClaim.IssueId.Value),
                WorkerVolumeNames.ScreenshotsReviewContainerPath,
                ReadOnly: true));
        }

        if (isOAuthMode)
        {
            await orchestrator.EnsureCredentialVolumeAsync(cancellationToken);
            volumeMounts.Add(new VolumeMount(CredentialVolume.VolumeName, CredentialVolume.ContainerPath));
            // Only the credential store is shared; CLAUDE_CONFIG_DIR is left at the container-local ~/.claude.
            envVars[CredentialVolume.SecureStorageDirEnvVar] = CredentialVolume.ContainerPath;
        }
        else
        {
            envVars[authVar!.Value.Key] = authVar.Value.Value;
        }

        Dictionary<string, string> labels = new()
        {
            ["foundry.worker-run-id"] = startingRun.Id.Value.ToString(),
        };

        WorkerContainerSpec spec = WorkerHardeningSpec.Apply(new(
            imageTag,
            envVars,
            labels,
            ["/entrypoint.sh"])
        {
            MemoryLimitMb = limits.MemoryLimitMb,
            CpuLimit = limits.CpuLimit,
            PidsLimit = limits.PidsLimit,
            VolumeMounts = volumeMounts,
            Files = [.. SystemPromptInput.Files(systemPrompt), .. commentImages.Files, .. PipelineFilesOf(reviewPrompt, revisionPipeline)],
            // The worker reaches the Package Source Proxy at host.docker.internal. Docker Desktop maps that name to its own
            // Windows-host address (192.168.65.254 and an IPv6 twin), not to the WSL2 distro Foundry may run in, so the
            // resolver picks the entry per dispatch instead of always using host-gateway.
            ExtraHosts = [await hostEntryResolver.ResolveAsync(cancellationToken)],
        });

        return nestedDocker
            ? Result<WorkerContainerSpec>.Ok(ApplyRootlessDinD(spec, startingRun.Id))
            : Result<WorkerContainerSpec>.Ok(spec);
    }

    private static WorkerContainerSpec ApplyRootlessDinD(WorkerContainerSpec spec, WorkerRunId runId)
    {
        return spec with
        {
            Capabilities = RootlessDindRunSpec.Capabilities,
            SecurityOptions = RootlessDindRunSpec.SecurityOptions,
            Devices = RootlessDindRunSpec.Devices,
            UnmaskSystemPaths = RootlessDindRunSpec.UnmaskSystemPaths,
            VolumeMounts =
            [
                .. spec.VolumeMounts,
                new VolumeMount(WorkerVolumeNames.DataRootVolumeName(runId), RootlessDindRunSpec.DataRootContainerPath),
            ],
        };
    }
}
