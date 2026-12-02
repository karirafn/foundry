using Foundry.Modules.Improvement.Contracts.Queries;

namespace Foundry.UnitTests.Fakes.Improvement;

/// <summary>An Improvement module whose open audit answers <paramref name="input"/> for any audit id.</summary>
public sealed class StubRetrospectiveInputQueries(RetrospectiveInput? input) : IRetrospectiveInputQueries
{
    public Task<RetrospectiveInput?> GetRetrospectiveInputAsync(Guid auditId, CancellationToken cancellationToken) =>
        Task.FromResult(input);
}
