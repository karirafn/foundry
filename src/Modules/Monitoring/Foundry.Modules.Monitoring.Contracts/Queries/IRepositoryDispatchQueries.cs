namespace Foundry.Modules.Monitoring.Contracts;

public interface IRepositoryDispatchQueries
{
    Task<RepositoryDispatchInfo?> GetDispatchInfoAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Whether <paramref name="repositoryId"/> can publish a run's work now, read from its covering account's token and
    /// its write probe; <see langword="null"/> only when the repository does not resolve. Unlike
    /// <see cref="GetDispatchInfoAsync"/>, an unusable token or a missing account is an answer, not <see langword="null"/>.
    /// </summary>
    Task<RepositoryPublishReadiness?> GetPublishReadinessAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken);

    /// <summary>
    /// The <c>nuget.config</c> a run of <paramref name="repositoryId"/> restores with, carrying
    /// <paramref name="runSourceToken"/>; <see langword="null"/> when the repository declares no Package Source the
    /// proxy serves, so the worker restores with the repository's own config.
    /// </summary>
    Task<WorkerNuGetConfig?> GetWorkerNuGetConfigAsync(
        MonitoredRepositoryId repositoryId,
        string runSourceToken,
        CancellationToken cancellationToken);

    /// <summary>
    /// The host and current Package Source declaration of each of <paramref name="repositoryIds"/> that exists, removed
    /// repositories included, so a removed repository keeps its host. An id that never existed is left out.
    /// </summary>
    Task<IReadOnlyList<RepositoryWaitFacts>> GetDispatchFactsAsync(
        IReadOnlyCollection<MonitoredRepositoryId> repositoryIds,
        CancellationToken cancellationToken);
}
