using Foundry.Modules.Improvement.Contracts.Queries;

namespace Foundry.Testing;

/// <summary>
/// In-memory <see cref="IPostmortemStatusQueries"/> returning the records registered in <see cref="Records"/>, and
/// recording every read.
/// </summary>
public sealed class StubPostmortemStatusQueries : IPostmortemStatusQueries
{
    private readonly List<IReadOnlyCollection<Guid>> _reads = [];

    public Dictionary<Guid, PostmortemStatusInfo> Records { get; } = [];

    public IReadOnlyList<IReadOnlyCollection<Guid>> Reads => _reads;

    public Task<IReadOnlyDictionary<Guid, PostmortemStatusInfo>> GetLatestPostmortemStatusesAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken)
    {
        _reads.Add(issueIds);
        Dictionary<Guid, PostmortemStatusInfo> result = issueIds
            .Distinct()
            .Where(Records.ContainsKey)
            .ToDictionary(id => id, id => Records[id]);

        return Task.FromResult<IReadOnlyDictionary<Guid, PostmortemStatusInfo>>(result);
    }
}
