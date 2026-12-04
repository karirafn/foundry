using Foundry.Shared;

namespace Foundry.Modules.Issues.Contracts.Events;

/// <summary>
/// Raised when an issue enters <c>completed</c>, or a failed state that no automatic retry will leave. The event is
/// written in the save that writes the issue's step transition row, and <paramref name="TransitionId"/> names that
/// terminal entry: a redelivered event carries the same id, while a later terminal entry gets a new one.
/// </summary>
/// <param name="Outcome"><see cref="CompletedOutcome"/> or <see cref="FailedOutcome"/>.</param>
/// <param name="PullRequestMerged">
/// Whether the issue's pull request merged: only ever true with <see cref="CompletedOutcome"/>. A completed issue whose
/// provider issue was closed without a merge carries false.
/// </param>
/// <param name="FinishedAt">
/// When the issue entered its terminal state, the time its terminal step transition row stores. <see langword="null"/>
/// only in an event written before the field existed.
/// </param>
public sealed record IssueFinished(
    Guid IssueId,
    string Outcome,
    Guid TransitionId,
    bool PullRequestMerged,
    DateTimeOffset? FinishedAt = null) : IIntegrationEvent
{
    public const string CompletedOutcome = "completed";
    public const string FailedOutcome = "failed";
}
