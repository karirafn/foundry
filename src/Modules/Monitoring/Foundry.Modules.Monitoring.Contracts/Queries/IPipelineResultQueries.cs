using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Contracts.Queries;

/// <summary>Reads a pull request's CI pipeline and its job logs from the provider with the repository's account token.</summary>
public interface IPipelineResultQueries
{
    /// <summary>
    /// The pipeline of the pull request at <paramref name="pullRequestUrl"/> on <paramref name="headCommit"/>, or on its
    /// current head when <see langword="null"/>: every job's name, status and page, and the end of the log of at most
    /// <see cref="PipelineJobLogResult.MaxExcerptsPerPipeline"/> jobs (one provider call per job, ADR 0066). A pull
    /// request with no pipeline on that commit fails.
    /// </summary>
    Task<Result<PipelineResults>> GetPipelineResultsAsync(
        MonitoredRepositoryId repositoryId,
        string pullRequestUrl,
        string? headCommit,
        CancellationToken cancellationToken);
}
