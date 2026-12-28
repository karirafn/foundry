using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Issues.Domain.Entities.States;

/// <summary>
/// An issue a triage worker is reading (ADR 0097). It holds a worker slot like any running worker, and leaves by its
/// run's verdict: <c>ready</c> through the dependency check, <c>needs_input</c> to awaiting input, <c>blocked</c> to
/// <see cref="TriageBlockedIssue"/>, or a failed run to <see cref="TriageFailedIssue"/>.
/// </summary>
public sealed class TriageInProgressIssue : Issue
{
    public override IssueStage Stage => IssueStage.Triage;

    internal override IssueClosedReaction IssueClosedReaction => IssueClosedReaction.Preserve.Instance;

    internal override PullRequestClosedReaction PullRequestClosedReaction => PullRequestClosedReaction.Ignore.Instance;

    public override bool NeedsAction => false;

    public override bool AwaitsDispatch => false;

    public override bool WaitsOnBlockers => false;

    public override string? TransitionCause => null;

    public override TimeBucket TimeBucket => TimeBucket.ClaudeWorking;

    public override IssueLifecycleStep LifecycleStep => IssueLifecycleStep.Triage;

    public override RunKind? RunKind => ValueObjects.RunKind.Triage;

    // Private parameterless constructor for EF Core materialization.
    private TriageInProgressIssue()
    {
    }

    private TriageInProgressIssue(IssueId id, DateTimeOffset enteredStateAt) : base(id, enteredStateAt)
    {
    }

    public WorkerRunId WorkerRunId { get; private set; }

    internal static TriageInProgressIssue FromTriageQueued(
        TriageQueuedIssue source,
        WorkerRunId workerRunId,
        DateTimeOffset claimedAt)
    {
        TriageInProgressIssue inProgress = new(source.Id, claimedAt);
        inProgress.CopySharedPropertiesFrom(source);
        inProgress.SetBlockedBy(source.BlockedBy);
        inProgress.WorkerRunId = workerRunId;
        return inProgress;
    }

    /// <summary>
    /// The run completed with a verdict on the issue body it was dispatched with: that body's spec fingerprint becomes
    /// the issue's <see cref="Issue.TriagedSpecHash"/>, which the state the verdict leads to carries.
    /// </summary>
    public void RecordTriagedSpec(SpecHash triagedSpecHash) => RecordTriagedSpecHash(triagedSpecHash);

    /// <summary>
    /// Triage judged the issue ready: it records the verdict and any <paramref name="decisions"/> it made as a decided
    /// clarification round (ADR 0123), then goes through the dependency check, queued when it has no open blockers and
    /// blocked otherwise. Decisions are raised with where the check sent the issue, so the thread can be told.
    /// </summary>
    public Issue MarkReady(TriageVerdict.Ready verdict, IReadOnlyList<TriageDecision> decisions, DateTimeOffset transitionedAt)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        ArgumentNullException.ThrowIfNull(decisions);

        RecordDecisions(decisions, verdict.DecidedAt);

        Issue released = ReleaseThroughDependencyCheck(verdict, transitionedAt);

        if (decisions.Count > 0)
        {
            AddDomainEvent(new Events.TriageDetailsDecided(
                Id,
                MonitoredRepositoryId,
                IssueNumber,
                decisions,
                released.WaitsOnBlockers ? TriageRelease.WaitingOnBlockers : TriageRelease.Queued,
                verdict.Demand,
                verdict.DemandReason));
        }

        return released;
    }

    /// <summary>
    /// Triage needs answers first: it records the verdict, opens a round with its questions and the
    /// <paramref name="decisions"/> it made beside them (ADR 0123), and waits for input, then triages again.
    /// </summary>
    public AwaitingInputIssue MarkNeedsInput(
        TriageVerdict.NeedsInput verdict,
        IReadOnlyList<TriageDecision> decisions,
        DateTimeOffset transitionedAt)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        ArgumentNullException.ThrowIfNull(decisions);

        AwaitingInputIssue awaiting = AwaitingInputIssue.FromTriageInProgress(this, verdict, decisions, transitionedAt);
        AddDomainEvent(new Events.IssueAwaitingInput(Id, MonitoredRepositoryId, IssueNumber));
        return awaiting;
    }

    /// <summary>
    /// Triage found open issues that must land first: it records the verdict and waits untriaged on the blockers it
    /// named, then on any already recorded.
    /// </summary>
    public TriageBlockedIssue MarkBlocked(TriageVerdict.Blocked verdict, DateTimeOffset transitionedAt)
    {
        ArgumentNullException.ThrowIfNull(verdict);

        TriageBlockedIssue blocked = TriageBlockedIssue.FromTriageInProgress(this, verdict, transitionedAt);
        AddDomainEvent(new Events.IssueTriageBlocked(Id, MonitoredRepositoryId));
        AddDomainEvent(new Events.TriageBlockersNamed(
            Id,
            MonitoredRepositoryId,
            IssueNumber,
            WorkerRunId,
            verdict.BlockedBy));
        return blocked;
    }

    /// <summary>
    /// A blocker triage named would close a dependency cycle: triage fails, so no link is written and the person
    /// removes one of the cycle's links before retrying.
    /// </summary>
    public TriageFailedIssue FailOnBlockerCycle(DependencyCycle cycle, DateTimeOffset failedAt)
    {
        ArgumentNullException.ThrowIfNull(cycle);

        string failureReason =
            $"Linking #{cycle.ClosingBlocker} as a blocker would close a dependency cycle: {cycle.Describe()}, "
            + "each blocked by the next. Remove one of these links, then retry triage.";
        return MarkFailed(failureReason, FailureCategory.BlockerCycle, failedAt);
    }

    public TriageFailedIssue MarkFailed(string failureReason, FailureCategory failureCategory, DateTimeOffset failedAt)
    {
        TriageFailedIssue failed = TriageFailedIssue.FromTriageInProgress(this, failureReason, failureCategory, failedAt);
        AddDomainEvent(new Events.IssueTriageFailed(Id, MonitoredRepositoryId));
        return failed;
    }
}
