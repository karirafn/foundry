using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;

namespace Foundry.Testing;

/// <summary>
/// <see cref="IRepositoryEligibilityQuery"/> that reports every requested repository eligible, on
/// <c>github.com</c> unless <paramref name="hostByRepository"/> names another host.
/// </summary>
public sealed class EveryRepositoryEligibleQuery(
    bool declaresPackageSources = false,
    IReadOnlyDictionary<Guid, string>? hostByRepository = null) : IRepositoryEligibilityQuery
{
    public Task<RepositoryEligibilityInfo?> GetEligibilityAsync(Guid repositoryId, CancellationToken cancellationToken) =>
        Task.FromResult<RepositoryEligibilityInfo?>(null);

    public Task<IReadOnlyList<EligibleRepository>> GetEligibleRepositoriesAsync(
        IReadOnlyCollection<Guid> repositoryIds,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EligibleRepository>>(
        [
            .. repositoryIds.Select(id => new EligibleRepository(
                id,
                0,
                1,
                hostByRepository?.GetValueOrDefault(id) ?? "github.com",
                declaresPackageSources)),
        ]);

    public Task<IReadOnlyDictionary<Guid, string>> GetEligibilityStatusesAsync(
        IReadOnlyCollection<Guid> repositoryIds,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
}
