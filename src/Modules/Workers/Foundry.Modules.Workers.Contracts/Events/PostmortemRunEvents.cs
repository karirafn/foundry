using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>
/// A Worker Slot was given to the postmortem requested for <paramref name="TransitionId"/>, the terminal entry of
/// <paramref name="IssueId"/>: its run exists and is preparing.
/// </summary>
public sealed record PostmortemRunClaimed(
    Guid IssueId,
    Guid TransitionId,
    WorkerRunId WorkerRunId,
    DateTimeOffset ClaimedAt) : IIntegrationEvent;

/// <summary>The postmortem run for <paramref name="IssueId"/> started its container.</summary>
public sealed record PostmortemRunStarted(
    Guid IssueId,
    WorkerRunId WorkerRunId,
    DateTimeOffset StartedAt) : IIntegrationEvent;

/// <summary>
/// A postmortem run failed. Published instead of <c>WorkerRunFailed</c>, because the run never claims its issue.
/// <paramref name="Category"/> is the failure's category token.
/// </summary>
public sealed record PostmortemRunFailed(
    Guid IssueId,
    WorkerRunId WorkerRunId,
    string Category,
    string Reason,
    DateTimeOffset FailedAt) : IIntegrationEvent;

/// <summary>
/// The postmortem requested for <paramref name="TransitionId"/> was dropped before it ran, because its issue or its
/// repository no longer exists.
/// </summary>
public sealed record PostmortemRequestDropped(
    Guid IssueId,
    Guid TransitionId,
    DateTimeOffset DroppedAt) : IIntegrationEvent;
