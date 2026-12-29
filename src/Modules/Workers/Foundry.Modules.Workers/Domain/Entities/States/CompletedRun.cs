using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Domain.Entities.States;

public sealed class CompletedRun : WorkerRun
{
    public const int ReviewCommentFailureMaxLength = 1000;

    // Private parameterless constructor for EF Core materialization.
    private CompletedRun()
    {
    }

    private CompletedRun(
        WorkerRunId id,
        IssueId? issueId,
        DateTimeOffset createdAt,
        int exitCode,
        DateTimeOffset completedAt,
        BranchName? branchName,
        PullRequestUrl? pullRequestUrl,
        RunResultSummary? resultSummary,
        WorkerRole role,
        string? image)
        : base(id, issueId, createdAt, role, image)
    {
        ExitCode = exitCode;
        CompletedAt = completedAt;
        BranchName = branchName;
        PullRequestUrl = pullRequestUrl;
        ResultSummary = resultSummary;
    }

    public int ExitCode { get; private set; }

    public DateTimeOffset CompletedAt { get; private set; }

    public BranchName? BranchName { get; private set; }

    public PullRequestUrl? PullRequestUrl { get; private set; }

    /// <summary>
    /// The redacted, Docker-timestamped container log tail, kept so a slow or stalled run can be
    /// diagnosed after its container is removed.
    /// </summary>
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

    /// <summary>
    /// Why posting the review comment on the run's pull request failed (ADR 0113); <see langword="null"/> when it was
    /// posted, for any other run, and for a review recorded before review comments were posted. A failed post is only
    /// recorded: it never changes how the review routes its issue and is not retried.
    /// </summary>
    public string? ReviewCommentFailure { get; private set; }

    /// <summary>Records why the review comment could not be posted, cut to <see cref="ReviewCommentFailureMaxLength"/>.</summary>
    public void RecordReviewCommentFailure(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (ReviewVerdict is null)
        {
            throw new InvalidOperationException("Only a run that recorded a review verdict posts a review comment.");
        }

        ReviewCommentFailure = reason.Length > ReviewCommentFailureMaxLength ? reason[..ReviewCommentFailureMaxLength] : reason;
    }

    internal static CompletedRun FromPublishing(
        PublishingRun publishing,
        int exitCode,
        BranchName? branchName,
        PullRequestUrl? pullRequestUrl,
        RunResultSummary? resultSummary,
        RunVerdict? verdict,
        string? containerOutput,
        RecordedReviewVerdict? reviewVerdict)
    {
        CompletedRun completed = new(
            publishing.Id,
            publishing.IssueId,
            publishing.CreatedAt,
            exitCode,
            DateTimeOffset.UtcNow,
            branchName,
            pullRequestUrl,
            resultSummary,
            publishing.Role,
            publishing.Image)
        {
            CancelRequestedAt = publishing.CancelRequestedAt,
            StartedAt = publishing.StartedAt,
            ExitedAt = publishing.ExitedAt,
            PublishedAt = publishing.PublishedAt,
            PublishedCommitSubjects = publishing.PublishedCommitSubjects,
            PullRequestSummary = publishing.PullRequestSummary,
            PullRequestDescriptionDraft = publishing.PullRequestDescriptionDraft,
            ContainerOutput = containerOutput,
        };

        completed.RecordVerdict(verdict);
        completed.RecordReviewVerdict(reviewVerdict);
        completed.CarryDispatchFactsFrom(publishing);
        completed.DiscardPipelineExcerpts();
        completed.CarryConfirmationFrom(publishing);
        completed.StorePullRequestBodyHash(publishing.PullRequestBodyHash);
        completed.RecordPublishFacts(
            publishing.PublishedHead,
            publishing.PublishedBranchCommitCount,
            publishing.Divergence,
            publishing.RevertedFiles,
            publishing.GenericFindings,
            publishing.Screenshots);
        return completed;
    }

    /// <summary>
    /// A review that completed without a container: its approval carried from an earlier review of the same change
    /// (ADR 0113).
    /// </summary>
    internal static CompletedRun FromStarting(StartingRun starting, RecordedReviewVerdict carriedVerdict)
    {
        CompletedRun completed = new(
            starting.Id,
            starting.IssueId,
            starting.CreatedAt,
            exitCode: 0,
            DateTimeOffset.UtcNow,
            branchName: null,
            pullRequestUrl: null,
            resultSummary: null,
            starting.Role,
            starting.Image);

        completed.RecordReviewVerdict(carriedVerdict);
        completed.CarryDispatchFactsFrom(starting);
        completed.DiscardPipelineExcerpts();
        return completed;
    }

    internal static CompletedRun FromActive(
        ActiveRun active,
        int exitCode,
        BranchName? branchName,
        PullRequestUrl? pullRequestUrl,
        RunResultSummary? resultSummary = null,
        RunVerdict? verdict = null,
        string? containerOutput = null,
        RecordedReviewVerdict? reviewVerdict = null)
    {
        DateTimeOffset completedAt = DateTimeOffset.UtcNow;
        CompletedRun completed = new(
            active.Id,
            active.IssueId,
            active.CreatedAt,
            exitCode,
            completedAt,
            branchName,
            pullRequestUrl,
            resultSummary,
            active.Role,
            active.Image)
        {
            CancelRequestedAt = active.CancelRequestedAt,
            StartedAt = active.StartedAt,
            ExitedAt = completedAt,
            ContainerOutput = containerOutput,
        };

        completed.RecordVerdict(verdict);
        completed.RecordReviewVerdict(reviewVerdict);
        completed.CarryDispatchFactsFrom(active);
        completed.DiscardPipelineExcerpts();
        return completed;
    }
}
