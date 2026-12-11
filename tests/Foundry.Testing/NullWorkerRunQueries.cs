using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

namespace Foundry.Testing;

public sealed class NullWorkerRunQueries(int consecutiveTransientRuns = 0) : IWorkerRunQueries
{
    public Task<Result<WorkerRunDetail>> GetWorkerRunDetailAsync(
        Guid workerRunId,
        CancellationToken cancellationToken)
        => Task.FromResult(Result<WorkerRunDetail>.Fail(new Error("Test.NotFound", "Not found")));

    public Task<WorkerRunLogResult> GetWorkerRunLogAsync(
        Guid workerRunId,
        CancellationToken cancellationToken)
        => Task.FromResult<WorkerRunLogResult>(new WorkerRunLogResult.RunNotFound());

    public Task<IReadOnlyDictionary<Guid, RunAggregate>> GetRunAggregatesForIssuesAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyDictionary<Guid, RunAggregate>>(new Dictionary<Guid, RunAggregate>());

    public Task<RunTotals> GetRunTotalsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
        => Task.FromResult(new RunTotals(0, 0L, 0, 0m, TokenTotal.None, TokenTotal.None));

    public Task<int> CountConsecutiveTransientRunsAsync(
        Guid issueId,
        int maxAttempts,
        CancellationToken cancellationToken)
        => Task.FromResult(consecutiveTransientRuns);

    public Task<IReadOnlyDictionary<Guid, DateTimeOffset>> GetRunEndTimesAsync(
        IReadOnlyCollection<Guid> workerRunIds,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyDictionary<Guid, DateTimeOffset>>(new Dictionary<Guid, DateTimeOffset>());

    public Task<IReadOnlyCollection<WorkerActivity>> GetActiveRunActivityAsync(
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyCollection<WorkerActivity>>([]);

    public Task<IReadOnlyDictionary<Guid, WorkerRunPhase>> GetRunPhasesForIssuesAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyDictionary<Guid, WorkerRunPhase>>(new Dictionary<Guid, WorkerRunPhase>());

    public Task<IReadOnlySet<Guid>> GetIssueIdsWithUnpublishedRunAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());

    public Task<IReadOnlySet<Guid>> GetIssueIdsWithSlotHoldingRunAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());

    public Task<IReadOnlySet<Guid>> GetIssueIdsWaitingForPublishRetryAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
}
