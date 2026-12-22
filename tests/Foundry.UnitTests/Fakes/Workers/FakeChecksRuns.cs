using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Modules.Workers.Contracts.Queries;

namespace Foundry.UnitTests.Fakes.Workers;

/// <summary>
/// Stands in for the Workers module's Checks Runs at the module boundary: holds the runs a test gives it and records the
/// requests made of it, which it answers with a queued run.
/// </summary>
internal sealed class FakeChecksRuns : IChecksRunQueries, IChecksRunner
{
    private readonly List<ChecksRunSnapshot> _runs = [];

    public List<(MonitoredRepositoryId RepositoryId, int IssueNumber, string BranchName, string HeadCommit)> Requests { get; } = [];

    public List<string> FoundCommits { get; } = [];

    /// <summary>Whether a request is refused as the runner refuses a branch name or commit it cannot use.</summary>
    public bool RefusesRequests { get; init; }

    public FakeChecksRuns With(MonitoredRepositoryId repositoryId, string headCommit, ChecksRunState state)
    {
        _runs.Add(new ChecksRunSnapshot(
            ChecksRunId.New(),
            repositoryId.Value,
            42,
            "feat/42-branch",
            headCommit,
            DateTimeOffset.UnixEpoch,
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

    public Task<ChecksRunAgainOutcome> RunAgainAsync(ChecksRunId id, CancellationToken cancellationToken) =>
        Task.FromResult(ChecksRunAgainOutcome.NotFound);
}
