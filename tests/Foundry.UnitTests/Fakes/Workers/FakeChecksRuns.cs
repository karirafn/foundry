using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Modules.Workers.Contracts.Queries;

namespace Foundry.UnitTests.Fakes.Workers;

/// <summary>
/// Stands in for the Workers module's Checks Runs at the module boundary: holds the runs a test gives it and records the
/// requests made of it, which it answers with a queued run.
/// </summary>
internal sealed class FakeChecksRuns : IChecksRunQueries, IChecksRunWaitQueries, IChecksRunner
{
    private readonly List<ChecksRunSnapshot> _runs = [];

    public List<(MonitoredRepositoryId RepositoryId, int IssueNumber, string BranchName, string HeadCommit)> Requests { get; } = [];

    public List<string> FoundCommits { get; } = [];

    /// <summary>Whether a request is refused as the runner refuses a branch name or commit it cannot use.</summary>
    public bool RefusesRequests { get; init; }

    /// <summary>What <see cref="GetWaitAsync"/> answers for every queued run.</summary>
    public ChecksRunWait Wait { get; set; } = new ChecksRunWait.StartingShortly();

    public FakeChecksRuns With(
        MonitoredRepositoryId repositoryId,
        string headCommit,
        ChecksRunState state,
        int issueNumber = 42,
        DateTimeOffset? requestedAt = null)
    {
        _runs.Add(new ChecksRunSnapshot(
            ChecksRunId.New(),
            repositoryId.Value,
            issueNumber,
            $"feat/{issueNumber}-branch",
            headCommit,
            requestedAt ?? DateTimeOffset.UnixEpoch,
            state));
        return this;
    }

    public FakeChecksRuns Finished(MonitoredRepositoryId repositoryId, string headCommit, ChecksRunResult result) =>
        With(
            repositoryId,
            headCommit,
            new ChecksRunState.Finished(result, DateTimeOffset.UnixEpoch, TimeSpan.FromMinutes(2), "log tail"));

    public Task<ChecksRunSnapshot?> GetAsync(ChecksRunId id, CancellationToken cancellationToken) =>
        Task.FromResult(_runs.FirstOrDefault(run => run.Id == id));

    public Task<ChecksRunSnapshot?> FindAsync(
        MonitoredRepositoryId repositoryId,
        string headCommit,
        CancellationToken cancellationToken)
    {
        FoundCommits.Add(headCommit);
        return Task.FromResult(_runs.FirstOrDefault(run =>
            run.RepositoryId == repositoryId.Value && run.HeadCommit == headCommit));
    }

    public Task<ChecksRunSnapshot?> FindNewestAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        CancellationToken cancellationToken) =>
        Task.FromResult(_runs
            .Where(run => run.RepositoryId == repositoryId.Value && run.IssueNumber == issueNumber)
            .MaxBy(run => run.RequestedAt));

    public Task<ChecksRunWait?> GetWaitAsync(ChecksRunId id, CancellationToken cancellationToken) =>
        Task.FromResult(_runs.FirstOrDefault(run => run.Id == id)?.State is ChecksRunState.Queued ? Wait : null);

    public Task<ChecksRunId> RequestAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        string branchName,
        string headCommit,
        CancellationToken cancellationToken)
    {
        Requests.Add((repositoryId, issueNumber, branchName, headCommit));
        if (RefusesRequests)
        {
            throw new ArgumentException($"'{branchName}' is not a branch name.", nameof(branchName));
        }

        With(repositoryId, headCommit, new ChecksRunState.Queued());
        return Task.FromResult(_runs[^1].Id);
    }

    public List<ChecksRunId> RanAgain { get; } = [];

    /// <summary>Queues a finished could-not-run run again, as the runner does; any other run is left as it is.</summary>
    public Task<ChecksRunAgainOutcome> RunAgainAsync(ChecksRunId id, CancellationToken cancellationToken)
    {
        int index = _runs.FindIndex(run => run.Id == id);
        if (index < 0)
        {
            return Task.FromResult(ChecksRunAgainOutcome.NotFound);
        }

        if (_runs[index].State is not ChecksRunState.Finished { Result: ChecksRunResult.CouldNotRun })
        {
            return Task.FromResult(ChecksRunAgainOutcome.NotCouldNotRun);
        }

        _runs[index] = _runs[index] with { State = new ChecksRunState.Queued() };
        RanAgain.Add(id);
        return Task.FromResult(ChecksRunAgainOutcome.Queued);
    }

    /// <summary>Removes every run, as if the Workers module no longer had them.</summary>
    public void Forget() => _runs.Clear();
}
