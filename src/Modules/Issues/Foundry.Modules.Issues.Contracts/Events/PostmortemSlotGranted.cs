using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// The dispatch order gave the reserved <paramref name="WorkerRunId"/> to the post-mortem waiting for the finished issue
/// <paramref name="IssueId"/> (ADR 0141); the Workers module starts it.
/// </summary>
public sealed record PostmortemSlotGranted(WorkerRunId WorkerRunId, Guid IssueId) : IIntegrationEvent;
