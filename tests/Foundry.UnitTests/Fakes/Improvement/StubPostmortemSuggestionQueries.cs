using Foundry.Modules.Improvement.Contracts.Queries;

namespace Foundry.UnitTests.Fakes.Improvement;

/// <summary>An Improvement module whose postmortem suggestions are fixed; none unless a test gives some.</summary>
public sealed class StubPostmortemSuggestionQueries(params PostmortemSuggestionEntry[] entries) : IPostmortemSuggestionQueries
{
    public List<Guid> RequestedRepositoryIds { get; } = [];

    public Task<IReadOnlyList<PostmortemSuggestionEntry>> GetPostmortemSuggestionsAsync(
        Guid monitoredRepositoryId,
        CancellationToken cancellationToken)
    {
        RequestedRepositoryIds.Add(monitoredRepositoryId);
        return Task.FromResult<IReadOnlyList<PostmortemSuggestionEntry>>(entries);
    }
}
