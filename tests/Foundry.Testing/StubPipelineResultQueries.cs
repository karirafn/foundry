using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Shared;

namespace Foundry.Testing;

/// <summary>
/// <see cref="IPipelineResultQueries"/> stub that answers a configured result (by default a failure: the pull request
/// has no pipeline) and records each pull request and commit it was asked about.
/// </summary>
public sealed class StubPipelineResultQueries(Result<PipelineResults>? result = null) : IPipelineResultQueries
{
    public const string NoPipelineMessage = "The pull request has no pipeline on its head commit.";

    private readonly List<(MonitoredRepositoryId RepositoryId, string PullRequestUrl, string? HeadCommit)> _requests = [];

    public IReadOnlyList<(MonitoredRepositoryId RepositoryId, string PullRequestUrl, string? HeadCommit)> Requests => _requests;

    public Task<Result<PipelineResults>> GetPipelineResultsAsync(
        MonitoredRepositoryId repositoryId,
        string pullRequestUrl,
        string? headCommit,
        CancellationToken cancellationToken)
    {
        _requests.Add((repositoryId, pullRequestUrl, headCommit));
        return Task.FromResult(result ?? Result<PipelineResults>.Fail(new Error("Pipeline.None", NoPipelineMessage)));
    }
}
