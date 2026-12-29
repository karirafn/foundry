using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Domain.Entities.States;

public sealed class FailedRun : WorkerRun
{
    // Private parameterless constructor for EF Core materialization.
    private FailedRun()
    {
    }

    private FailedRun(
        WorkerRunId id,
        IssueId? issueId,
        DateTimeOffset createdAt,
        FailureReason reason,
        DateTimeOffset failedAt,
        BranchName? branchName,
        string? containerOutput,
        RunResultSummary? resultSummary,
        WorkerRole role,
        string? image)
        : base(id, issueId, createdAt, role, image)
    {
        Reason = reason;
        FailedAt = failedAt;
        BranchName = branchName;
        ContainerOutput = containerOutput;
        ResultSummary = resultSummary;
    }

    public FailureReason Reason { get; private set; } = null!;

    public DateTimeOffset FailedAt { get; private set; }

    public BranchName? BranchName { get; private set; }

    public string? ContainerOutput { get; private set; }

    public RunResultSummary? ResultSummary { get; private set; }

    /// <summary>
    /// Carried over from <see cref="ActiveRun.CancelRequestedAt"/> so a run that resolved
    /// before a pending cancel took effect can be told apart.
    /// </summary>
    public DateTimeOffset? CancelRequestedAt { get; private set; }

    /// <summary>
    /// When the run's container started; <see langword="null"/> for a run that never started one. Kept from the state
    /// that reached it, so the run's phase times outlive it.
    /// </summary>
    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>
    /// When Foundry observed the run's container end: the exit a publishing run recorded, or the terminal time of a run
    /// that ended straight from running. <see langword="null"/> for a run that never started a container.
    /// </summary>
    public DateTimeOffset? ExitedAt { get; private set; }

    /// <summary>When Foundry last finished publishing the run's commits; <see langword="null"/> for a run that never did.</summary>
    public DateTimeOffset? PublishedAt { get; private set; }

    /// <summary>
    /// The subjects of the commits the Publisher pushed, oldest first, kept from the unpublished state that reached this
    /// one; empty for a run that pushed none or ended before runs kept them.
    /// </summary>
    public IReadOnlyList<string> PublishedCommitSubjects { get; private set; } = [];

    /// <summary>
    /// The verdict's <c>pullRequest.summary</c> as the run wrote it, kept from the unpublished state that reached this one;
    /// <see langword="null"/> when it wrote none or ended without publishing.
    /// </summary>
    public string? PullRequestSummary { get; private set; }

    /// <summary>
    /// The verdict's <c>pullRequest</c> description fields as the run wrote them, kept from the unpublished state that
    /// reached this one so a later revision run of the issue is shown them; <see langword="null"/> when it wrote none.
    /// </summary>
    public RunPullRequestDescription? PullRequestDescriptionDraft { get; private set; }

    internal static FailedRun FromStarting(StartingRun starting, FailureReason reason)
    {
        FailedRun failed = new(
            starting.Id,
            starting.IssueId,
            starting.CreatedAt,
            reason,
            DateTimeOffset.UtcNow,
            branchName: null,
            containerOutput: null,
            resultSummary: null,
            starting.Role,
            starting.Image);
        failed.CarryDispatchFactsFrom(starting);
        failed.DiscardPipelineExcerpts();
        return failed;
    }

    internal static FailedRun FromUnpublished(
        UnpublishedRun unpublished,
        FailureReason reason,
        string? containerOutput,
        RunResultSummary? resultSummary,
        RunVerdict? verdict)
    {
        FailedRun failed = new(
            unpublished.Id,
            unpublished.IssueId,
            unpublished.CreatedAt,
            reason,
            DateTimeOffset.UtcNow,
            unpublished.BranchName,
            containerOutput,
            resultSummary,
            unpublished.Role,
            unpublished.Image)
        {
            CancelRequestedAt = unpublished.CancelRequestedAt,
            StartedAt = unpublished.StartedAt,
            ExitedAt = unpublished.ExitedAt,
            PublishedAt = unpublished.PublishedAt,
            PublishedCommitSubjects = unpublished.PublishedCommitSubjects,
            PullRequestSummary = unpublished.PullRequestSummary,
            PullRequestDescriptionDraft = unpublished.PullRequestDescriptionDraft,
        };

        failed.RecordVerdict(verdict);
        failed.CarryDispatchFactsFrom(unpublished);
        failed.DiscardPipelineExcerpts();
        failed.CarryConfirmationFrom(unpublished);
        failed.StorePullRequestBodyHash(unpublished.PullRequestBodyHash);
        failed.RecordPublishFacts(
            unpublished.PublishedHead,
            unpublished.PublishedBranchCommitCount,
            unpublished.Divergence,
            unpublished.RevertedFiles,
            unpublished.GenericFindings,
            unpublished.Screenshots);
        return failed;
    }

    internal static FailedRun FromActive(
        ActiveRun active,
        FailureReason reason,
        string? containerOutput = null,
        RunResultSummary? resultSummary = null,
        RunVerdict? verdict = null)
    {
        DateTimeOffset failedAt = DateTimeOffset.UtcNow;
        FailedRun failed = new(
            active.Id,
            active.IssueId,
            active.CreatedAt,
            reason,
            failedAt,
            active.BranchName,
            containerOutput,
            resultSummary,
            active.Role,
            active.Image)
        {
            CancelRequestedAt = active.CancelRequestedAt,
            StartedAt = active.StartedAt,
            ExitedAt = failedAt,
        };

        failed.RecordVerdict(verdict);
        failed.CarryDispatchFactsFrom(active);
        failed.DiscardPipelineExcerpts();
        return failed;
    }
}
