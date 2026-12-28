using Foundry.Modules.Improvement.Contracts.Queries;

namespace Foundry.UnitTests.Fakes.Improvement;

/// <summary>
/// An Improvement module whose suggestions answer <paramref name="input"/> for any request; with no input, no suggestion
/// awaits any request.
/// </summary>
public sealed class StubVettingInputQueries(VettingInput? input = null) : IVettingInputQueries
{
    public Task<VettingInput?> GetVettingInputAsync(Guid suggestionId, Guid vettingId, CancellationToken cancellationToken) =>
        Task.FromResult(input is null ? null : input with { SuggestionId = suggestionId, VettingId = vettingId });
}
