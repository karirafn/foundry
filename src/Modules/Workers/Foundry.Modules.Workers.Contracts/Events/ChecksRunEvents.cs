using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts.Events;

/// <summary>
/// The Checks Run <paramref name="ChecksRunId"/> of <paramref name="HeadCommit"/> finished with
/// <paramref name="Result"/>. A could-not-run result that is retried automatically is not finished, so it raises nothing.
/// </summary>
public sealed record ChecksRunFinished(
    Guid ChecksRunId,
    Guid RepositoryId,
    int IssueNumber,
    string HeadCommit,
    ChecksRunResult Result,
    DateTimeOffset FinishedAt) : IIntegrationEvent;
