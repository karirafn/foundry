using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

namespace Foundry.Testing;

/// <summary>
/// In-memory <see cref="IRevertedFileRestoreQueries"/>: <see cref="GetAsync"/> returns <see cref="Status"/>, and
/// <see cref="GetOffersAsync"/> returns the offers passed to <see cref="Offer"/> for the requested paths, in their order.
/// </summary>
public sealed class StubRevertedFileRestoreQueries : IRevertedFileRestoreQueries
{
    private readonly List<RevertedFileOffer> _offers = [];

    public RevertedFileRestoreStatus Status { get; set; } = new RevertedFileRestoreStatus.None();

    public void Offer(RevertedFileOffer offer) => _offers.Add(offer);

    public Task<RevertedFileRestoreStatus> GetAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        CancellationToken cancellationToken) =>
        Task.FromResult(Status);

    public Task<IReadOnlyList<RevertedFileOffer>> GetOffersAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        IReadOnlyCollection<string> paths,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RevertedFileOffer>>(
            [.. paths.Distinct(StringComparer.Ordinal)
                .Select(path => _offers.FirstOrDefault(offer => offer.Path == path))
                .OfType<RevertedFileOffer>()]);
}
