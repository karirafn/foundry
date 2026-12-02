using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>A run exited because the account ran out of credits. <paramref name="IssueId"/> is <see langword="null"/> for a run with no issue.</summary>
public sealed record WorkerCreditsExhausted(
    WorkerRunId WorkerRunId,
    Guid? IssueId) : IIntegrationEvent;
