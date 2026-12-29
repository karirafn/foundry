using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

using WorkerRunCompletedEvent = Foundry.Modules.Workers.Domain.Events.WorkerRunCompleted;
using WorkerRunFailedEvent = Foundry.Modules.Workers.Domain.Events.WorkerRunFailed;
using WorkerRunStartedEvent = Foundry.Modules.Workers.Domain.Events.WorkerRunStarted;

namespace Foundry.Modules.Workers.Domain.Entities.States;

public sealed class StartingRun : WorkerRun
{
    // Private parameterless constructor for EF Core materialization.
    private StartingRun()
    {
    }

    private StartingRun(WorkerRunId id, IssueId? issueId, DateTimeOffset createdAt, WorkerRole role, string? image)
        : base(id, issueId, createdAt, role, image)
    {
    }

    /// <summary>
    /// Begins a run. <paramref name="role"/> defaults to <see cref="WorkerRole.Implement"/>; <paramref name="image"/> is the
    /// worker image the run is dispatched on (see <see cref="WorkerRun.Image"/>). <paramref name="refusesNeedsInput"/> marks a run started
    /// by Continue without answer (see <see cref="WorkerRun.RefusesNeedsInput"/>). <paramref name="claim"/> is the claim the
    /// run is started from, kept so the run starts outside the event that claimed it; the run records the kind of its
    /// dispatch context. <paramref name="foundryCommit"/> is the commit of the Foundry build that claims the run.
    /// </summary>
    /// <remarks>
    /// Every run mints a Run Source Token (ADR 0112): the run persists only its hash, and the token itself is readable
    /// from <see cref="SourceToken"/> on the begun run alone.
    /// </remarks>
    public static StartingRun Begin(
        IssueId issueId,
        WorkerRunId workerRunId,
        WorkerRole? role = null,
        string? image = null,
        bool refusesNeedsInput = false,
        RunModel? runModel = null,
        ClaimedIssueDispatch? claim = null,
        string? foundryCommit = null)
    {
        RunSourceToken sourceToken = RunSourceToken.Mint();
        StartingRun starting = new(workerRunId, issueId, DateTimeOffset.UtcNow, role ?? WorkerRole.Implement, image)
        {
            SourceToken = sourceToken,
            Claim = claim,
        };
        starting.StoreSourceTokenHash(sourceToken.Hash);
        starting.RecordClaimOrigin(claim is null ? null : DispatchContextKind.Of(claim.Context), foundryCommit);
        if (runModel is not null)
        {
            starting.StoreRunModel(runModel);
        }
        if (refusesNeedsInput)
        {
            starting.RefuseNeedsInput();
        }

        return starting;
    }

    /// <summary>
    /// Begins a run for <paramref name="finishedIssue"/> without claiming it, for a role whose runs do not claim their
    /// issue (<see cref="WorkerRole.ClaimsIssue"/>). The run holds the issue's id and never changes its state.
    /// </summary>
    public static StartingRun BeginForFinishedIssue(
        FinishedIssueDispatch finishedIssue,
        WorkerRunId workerRunId,
        WorkerRole role,
        string image,
        RunModel runModel,
        string? foundryCommit)
    {
        ArgumentNullException.ThrowIfNull(finishedIssue);
        ArgumentNullException.ThrowIfNull(role);
        ArgumentNullException.ThrowIfNull(runModel);

        if (role.ClaimsIssue)
        {
            throw new InvalidOperationException($"The '{role.Name}' role claims its issue, so its run starts from a claim.");
        }

        RunSourceToken sourceToken = RunSourceToken.Mint();
        StartingRun starting = new(workerRunId, finishedIssue.IssueId, DateTimeOffset.UtcNow, role, image)
        {
            SourceToken = sourceToken,
            FinishedIssue = finishedIssue,
        };
        starting.StoreSourceTokenHash(sourceToken.Hash);
        starting.RecordClaimOrigin(null, foundryCommit);
        starting.StoreRunModel(runModel);

        return starting;
    }

    /// <summary>
    /// Begins a run that belongs to no issue, for a role whose subject is <see cref="RunSubjectKind.None"/> (the
    /// retrospective). The run holds no issue id and records the audit it runs for.
    /// </summary>
    public static StartingRun BeginWithoutIssue(
        Guid auditId,
        WorkerRunId workerRunId,
        WorkerRole role,
        string image,
        RunModel runModel,
        string? foundryCommit)
    {
        ArgumentNullException.ThrowIfNull(role);
        ArgumentNullException.ThrowIfNull(runModel);

        if (role.SubjectKind != RunSubjectKind.None)
        {
            throw new InvalidOperationException($"The '{role.Name}' role runs for an issue, so its run holds one.");
        }

        RunSourceToken sourceToken = RunSourceToken.Mint();
        StartingRun starting = new(workerRunId, issueId: null, DateTimeOffset.UtcNow, role, image)
        {
            SourceToken = sourceToken,
        };
        starting.StoreSourceTokenHash(sourceToken.Hash);
        starting.StoreAuditId(auditId);
        starting.RecordClaimOrigin(null, foundryCommit);
        starting.StoreRunModel(runModel);

        return starting;
    }

    /// <summary>
    /// Begins a vetting run, which belongs to no issue: it records the suggestion it judges and the request it serves,
    /// which its verdict or failure carries back (ADR 0144).
    /// </summary>
    public static StartingRun BeginVetting(
        Guid suggestionId,
        Guid vettingId,
        WorkerRunId workerRunId,
        WorkerRole role,
        string image,
        RunModel runModel,
        string? foundryCommit)
    {
        ArgumentNullException.ThrowIfNull(role);
        ArgumentNullException.ThrowIfNull(runModel);

        if (role.SubjectKind != RunSubjectKind.None)
        {
            throw new InvalidOperationException($"The '{role.Name}' role runs for an issue, so its run holds one.");
        }

        RunSourceToken sourceToken = RunSourceToken.Mint();
        StartingRun starting = new(workerRunId, issueId: null, DateTimeOffset.UtcNow, role, image)
        {
            SourceToken = sourceToken,
        };
        starting.StoreSourceTokenHash(sourceToken.Hash);
        starting.StoreVetting(suggestionId, vettingId);
        starting.RecordClaimOrigin(null, foundryCommit);
        starting.StoreRunModel(runModel);

        return starting;
    }

    /// <summary>Records the entry ids of the evidence the vetting run was supplied; a rework may cite only these.</summary>
    public void RecordSuppliedEvidenceIds(IReadOnlyList<string> evidenceIds)
    {
        ArgumentNullException.ThrowIfNull(evidenceIds);
        StoreSuppliedEvidenceIds([.. evidenceIds]);
    }

    /// <summary>Records why the vetting run reads no checkout of the repository its suggestion targets.</summary>
    public void RecordTargetUnavailable(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        StoreTargetUnavailableReason(reason);
    }

    /// <summary>Records the Foundry source the retrospective read; its completion checks the verdict's files against it.</summary>
    public void RecordSuppliedSource(RetrospectiveSourceFacts source)
    {
        ArgumentNullException.ThrowIfNull(source);
        StoreSuppliedSource(source);
    }

    /// <summary>
    /// The finished issue the run was begun for without a claim; <see langword="null"/> for a run begun from a claim.
    /// </summary>
    public FinishedIssueDispatch? FinishedIssue { get; private init; }

    /// <summary>
    /// The run's Run Source Token, for its worker. Set only on the run <see cref="Begin"/> returned: it is never
    /// persisted, so a run loaded from the database has none.
    /// </summary>
    public RunSourceToken? SourceToken { get; private init; }

    /// <summary>
    /// The claim the run was begun from; <see langword="null"/> for a run begun without one, which is never started
    /// from it.
    /// </summary>
    public ClaimedIssueDispatch? Claim { get; private init; }

    /// <summary>
    /// Marks the start attempted at <paramref name="attemptedAt"/> and mints the run's Run Source Token for it (ADR 0112):
    /// a run loaded from the database has no token, so the start gets a fresh one and the run keeps only its hash. A start
    /// is attempted at most once, so an interrupted start is left to fail as stale rather than started twice.
    /// </summary>
    public RunSourceToken BeginStartAttempt(DateTimeOffset attemptedAt)
    {
        if (Claim is null && FinishedIssue is null && AuditId is null && VettingId is null)
        {
            throw new InvalidOperationException($"Worker run {Id} has no claim, finished issue, audit or vetting to start from.");
        }

        if (StartAttemptedAt is not null)
        {
            throw new InvalidOperationException($"Starting worker run {Id} was already attempted.");
        }

        RunSourceToken sourceToken = RunSourceToken.Mint();
        StoreSourceTokenHash(sourceToken.Hash);
        StoreStartAttemptedAt(attemptedAt);
        return sourceToken;
    }

    /// <summary>Records how long the Publisher's Prepare took, on success or failure; later states carry it.</summary>
    public void RecordPrepareDuration(TimeSpan duration)
    {
        StorePrepareDuration(duration);
    }

    /// <summary>Records how long the dependency scan took, whether it returned or failed; later states carry it.</summary>
    public void RecordDependencyScanDuration(TimeSpan duration)
    {
        StoreDependencyScanDuration(duration);
    }

    /// <summary>
    /// Records the base the Publisher prepared for the run (ADR 0100) from <paramref name="repositoryId"/>; later states
    /// carry both.
    /// </summary>
    public void RecordPreparedBase(RunBase runBase, MonitoredRepositoryId repositoryId)
    {
        ArgumentNullException.ThrowIfNull(runBase);
        RecordBase(runBase, repositoryId);
    }

    /// <summary>Records the open issues Foundry supplied in the run's Tracker Context before prompt fitting; later states carry them.</summary>
    public void RecordSuppliedOpenIssues(TrackerContext trackerContext)
    {
        ArgumentNullException.ThrowIfNull(trackerContext);

        IEnumerable<int> openReferencedNumbers = trackerContext.ReferencedIssues
            .Where(referenced => referenced.IsOpen)
            .Select(referenced => referenced.Number);
        IEnumerable<int> indexNumbers = (trackerContext.OpenIssues ?? [])
            .Select(openIssue => openIssue.Number);

        StoreSuppliedOpenIssueNumbers([.. openReferencedNumbers.Concat(indexNumbers).Distinct()]);
    }

    /// <summary>Records whether the run's prompt asked for a pull request screenshot set; later states carry it.</summary>
    public void RecordScreenshotRequirement(ScreenshotRequirement screenshotRequirement)
    {
        StoreScreenshotRequirement(screenshotRequirement);
    }

    /// <summary>Records the description items the run's prompt asked it to answer; later states carry them.</summary>
    public void RecordDescriptionItems(IReadOnlyList<string> descriptionItems)
    {
        ArgumentNullException.ThrowIfNull(descriptionItems);
        StoreDescriptionItems(descriptionItems);
    }

    /// <summary>Records the fingerprint of the spec the issue body supplied to the run states; later states carry it.</summary>
    public void RecordSuppliedSpecHash(SpecHash specHash)
    {
        ArgumentNullException.ThrowIfNull(specHash);
        StoreSuppliedSpecHash(specHash);
    }

    /// <summary>Records the facts a postmortem run was supplied; its completion carries them to the intake.</summary>
    public void RecordSuppliedPostmortemFacts(IReadOnlyList<PostmortemFact> facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        StoreSuppliedPostmortemFacts([.. facts]);
    }

    /// <summary>Records the suggestions a postmortem run was supplied; its completion carries them to the intake.</summary>
    public void RecordSuppliedPostmortemSuggestions(IReadOnlyList<PostmortemSuggestionRef> suggestions)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        StoreSuppliedPostmortemSuggestions([.. suggestions]);
    }

    /// <summary>
    /// Records the facts code computed for a review run (ADR 0114): its pull request, reviewed commit and patch-id, its
    /// classified changed paths and the flag over them, and the issue's acceptance criteria. Later states carry them, so
    /// the verdict is checked against the same facts after a restart.
    /// </summary>
    public void RecordSuppliedReviewFacts(SuppliedReviewFacts suppliedReviewFacts)
    {
        ArgumentNullException.ThrowIfNull(suppliedReviewFacts);
        StoreSuppliedReviewFacts(suppliedReviewFacts);
    }

    public ActiveRun Activate(
        ContainerId containerId,
        BranchName? branchName,
        MonitoredRepositoryId? monitoredRepositoryId)
    {
        ActiveRun active = ActiveRun.FromStarting(this, containerId, branchName, monitoredRepositoryId);
        AddDomainEvent(new WorkerRunStartedEvent(Id, IssueId));
        return active;
    }

    /// <summary>
    /// Completes the review without starting a container (ADR 0113): the change it was dispatched to review is unchanged
    /// since an earlier approval, so <paramref name="carriedVerdict"/> is that approval carried to the new head.
    /// </summary>
    public CompletedRun CompleteCarried(RecordedReviewVerdict carriedVerdict)
    {
        ArgumentNullException.ThrowIfNull(carriedVerdict);
        if (carriedVerdict.CarriedFrom is null || SuppliedReviewFacts is null)
        {
            throw new InvalidOperationException("Only a review run with its supplied facts completes with a carried approval.");
        }

        CompletedRun completed = CompletedRun.FromStarting(this, carriedVerdict);
        AddDomainEvent(new WorkerRunCompletedEvent(Id, IssueId, BranchName: null, PullRequestUrl: null));
        return completed;
    }

    public FailedRun Fail(FailureReason reason)
    {
        FailedRun failed = FailedRun.FromStarting(this, reason);
        AddDomainEvent(new WorkerRunFailedEvent(Id, IssueId, reason.Summary, reason.CategoryToken, BranchName: null, Role.ClaimsIssue, AuditId, SuggestionId, VettingId));
        return failed;
    }
}
