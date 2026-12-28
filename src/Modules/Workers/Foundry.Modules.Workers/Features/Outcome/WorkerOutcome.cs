using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Outcome;

internal abstract record WorkerOutcome
{
    private WorkerOutcome()
    {
    }

    /// <summary>
    /// The merge request is merged and the issue is complete.
    /// </summary>
    internal sealed record Completed(
        BranchName BranchName,
        PullRequestUrl PullRequestUrl,
        string? ContainerOutput,
        RunResultSummary? Summary) : WorkerOutcome;

    /// <summary>
    /// A merge request exists and is open; the issue moves to review.
    /// </summary>
    internal sealed record Review(
        BranchName BranchName,
        PullRequestUrl PullRequestUrl,
        string? ContainerOutput,
        RunResultSummary? Summary) : WorkerOutcome;

    /// <summary>
    /// The run failed but the branch has commits — the issue may be retried from this branch.
    /// </summary>
    internal sealed record ContinuableFailure(
        BranchName BranchName,
        FailureReason FailureReason,
        string? ContainerOutput,
        RunResultSummary? Summary) : WorkerOutcome;

    /// <summary>
    /// The run failed with no recoverable commits. <see cref="Verdict"/> is the verdict to record in place of the
    /// one read at exit, for a failure that voids it; <see langword="null"/> keeps the one read at exit.
    /// </summary>
    internal sealed record Failure(
        FailureReason FailureReason,
        string? ContainerOutput,
        RunResultSummary? Summary,
        RunVerdict? Verdict = null) : WorkerOutcome;

    /// <summary>
    /// The container exited cleanly with no commits — the issue is unchanged.
    /// </summary>
    internal sealed record Unchanged(
        BranchName BranchName,
        string? ContainerOutput,
        RunResultSummary? Summary) : WorkerOutcome;

    /// <summary>
    /// The run exited 0 with a schema-valid <c>needs_input</c> verdict (ADR 0096): it stopped to ask a person.
    /// <see cref="PullRequestUrl"/> is the open merge request the run left, or <see langword="null"/> when there is
    /// none; <see cref="BranchHasCommits"/> tells whether the run pushed anything.
    /// </summary>
    internal sealed record NeedsInput(
        BranchName BranchName,
        PullRequestUrl? PullRequestUrl,
        bool BranchHasCommits,
        IReadOnlyList<InputQuestion> Questions,
        string? ContainerOutput,
        RunResultSummary? Summary) : WorkerOutcome;

    /// <summary>
    /// A triage run exited 0 with a schema-valid verdict (ADR 0097). It leaves no branch or merge request: the verdict
    /// is its whole outcome.
    /// </summary>
    internal sealed record TriageCompleted(
        TriageVerdict Verdict,
        string? ContainerOutput,
        RunResultSummary? Summary) : WorkerOutcome;

    /// <summary>
    /// A review run exited 0 with a verdict that passed every check against its supplied facts (ADR 0113). It leaves no
    /// branch or merge request: the checked verdict and the outcome code derived from it are its whole outcome.
    /// </summary>
    internal sealed record ReviewCompleted(
        ReviewVerdict.Valid Verdict,
        string? ContainerOutput,
        RunResultSummary? Summary) : WorkerOutcome;

    /// <summary>A postmortem run exited 0 with a schema-valid verdict. It leaves no branch and never moves its issue.</summary>
    internal sealed record PostmortemCompleted(
        PostmortemVerdict Verdict,
        string? ContainerOutput,
        RunResultSummary? Summary) : WorkerOutcome;

    /// <summary>A retrospective run exited 0 with a schema-valid verdict. It belongs to no issue and leaves no branch.</summary>
    internal sealed record RetrospectiveCompleted(
        RetrospectiveVerdict Verdict,
        string? ContainerOutput,
        RunResultSummary? Summary) : WorkerOutcome;

    /// <summary>
    /// A vetting run exited 0 with a schema-valid verdict whose rework cites only supplied evidence. It belongs to no issue
    /// and leaves no branch.
    /// </summary>
    internal sealed record VettingCompleted(
        VettingVerdict Verdict,
        string? ContainerOutput,
        RunResultSummary? Summary) : WorkerOutcome;

    /// <summary>
    /// A transient or unknown provider error; the caller should not transition state and may retry.
    /// </summary>
    internal sealed record Indeterminate(Error Error) : WorkerOutcome;
}
