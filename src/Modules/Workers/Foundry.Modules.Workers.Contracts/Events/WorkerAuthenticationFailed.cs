using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>A run exited because its credential was rejected. <paramref name="IssueId"/> is <see langword="null"/> for a run with no issue.</summary>
public sealed record WorkerAuthenticationFailed(
    WorkerRunId WorkerRunId,
    Guid? IssueId,
    string Reason) : IIntegrationEvent;
