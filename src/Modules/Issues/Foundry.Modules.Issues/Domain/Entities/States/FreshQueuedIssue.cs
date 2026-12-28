using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Issues.Domain.Entities.States;

public sealed class FreshQueuedIssue : QueuedIssue
{
    public override IssueStage Stage => IssueStage.Implement;

    internal override IssueClosedReaction IssueClosedReaction => IssueClosedReaction.Rest.Instance;

    internal override PullRequestClosedReaction PullRequestClosedReaction => PullRequestClosedReaction.Ignore.Instance;

    public override bool NeedsAction => false;

    public override bool AwaitsDispatch => true;

    public override bool WaitsOnBlockers => false;

    public override string? TransitionCause => null;

    public override TimeBucket TimeBucket => TimeBucket.Waiting;

    public override IssueLifecycleStep LifecycleStep => IssueLifecycleStep.Queued;

    public override RunKind? RunKind => ValueObjects.RunKind.Fresh;

    // Private parameterless constructor for EF Core materialization.
    private FreshQueuedIssue()
    {
    }

    private FreshQueuedIssue(IssueId id, DateTimeOffset enteredStateAt) : base(id, enteredStateAt)
    {
    }

    public override int TierRank => 4;

    public override BranchName? DispatchBranchName => GeneratedBranchName;

    public override DispatchContext Context =>
        new DispatchContext.Fresh(GeneratedBranchName.Value) { ContinuedWithoutAnswer = ContinuedWithoutAnswer };

    internal BranchName GeneratedBranchName =>
        BranchName.Generate(KindClassification, IssueNumber, Title);

    internal static FreshQueuedIssue FromBlocked(BlockedIssue blocked, DateTimeOffset transitionedAt)
    {
        FreshQueuedIssue queued = new(blocked.Id, transitionedAt);
        queued.CopySharedPropertiesFrom(blocked);
        return queued;
    }

    internal static FreshQueuedIssue FromTriage(Issue source, TriageVerdict.Ready? verdict, DateTimeOffset transitionedAt)
    {
        FreshQueuedIssue queued = new(source.Id, transitionedAt);
        queued.CopySharedPropertiesFrom(source);
        if (verdict is not null)
        {
            queued.RecordTriageVerdict(verdict);
        }

        return queued;
    }

    internal static FreshQueuedIssue FromRetry(Issue source, DateTimeOffset transitionedAt)
    {
        FreshQueuedIssue queued = new(source.Id, transitionedAt);
        queued.CopySharedPropertiesFrom(source);
        return queued;
    }

    internal static FreshQueuedIssue FromAwaitingInput(
        AwaitingInputIssue source,
        ClarificationInput input,
        DateTimeOffset answeredAt,
        DateTimeOffset transitionedAt)
    {
        FreshQueuedIssue queued = new(source.Id, transitionedAt);
        queued.CopySharedPropertiesFrom(source);
        queued.AnswerClarification(input, answeredAt);
        queued.ContinuedWithoutAnswer = input.IsContinuedWithoutAnswer;
        return queued;
    }

    public BlockedIssue Block(IReadOnlyList<int> blockers, DateTimeOffset transitionedAt)
    {
        if (blockers.Count == 0)
        {
            throw new InvalidOperationException("Cannot block an issue without specifying at least one blocker.");
        }

        BlockedIssue blocked = BlockedIssue.FromQueued(this, blockers, transitionedAt);
        AddDomainEvent(new Events.IssueBlocked(Id, MonitoredRepositoryId));
        return blocked;
    }

    /// <summary>
    /// The issue's branch already carries commits the default branch lacks (work from a run Foundry has no record of),
    /// so the issue continues on that branch instead of re-implementing it from the default branch.
    /// </summary>
    public ContinuationQueuedIssue AdoptBranch(DateTimeOffset transitionedAt)
    {
        ContinuationQueuedIssue queued = ContinuationQueuedIssue.FromFreshQueued(this, GeneratedBranchName, transitionedAt);
        AddDomainEvent(new Events.IssueContinuationQueued(Id, MonitoredRepositoryId));
        return queued;
    }

    /// <summary>Re-triage: an operator sends the queued issue back to triage.</summary>
    public TriageQueuedIssue Retriage(DateTimeOffset transitionedAt)
    {
        TriageQueuedIssue queued = TriageQueuedIssue.FromRetriage(this, transitionedAt);
        AddDomainEvent(new Events.IssueTriageQueued(Id, MonitoredRepositoryId));
        return queued;
    }

    public override InProgressIssue Claim(WorkerRunId workerRunId, DateTimeOffset claimedAt)
    {
        RecordStarted(claimedAt);
        InProgressIssue inProgress = InProgressIssue.FromQueued(this, workerRunId, claimedAt);
        AddDomainEvent(new Events.IssueInProgress(Id, MonitoredRepositoryId));
        return inProgress;
    }
}
