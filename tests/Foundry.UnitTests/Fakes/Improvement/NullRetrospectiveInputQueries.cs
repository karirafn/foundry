using Foundry.Modules.Improvement.Contracts.Queries;

namespace Foundry.UnitTests.Fakes.Improvement;

/// <summary>An Improvement module with no open audit: every retrospective input read returns none.</summary>
public sealed class NullRetrospectiveInputQueries : IRetrospectiveInputQueries
{
    public Task<RetrospectiveInput?> GetRetrospectiveInputAsync(Guid auditId, CancellationToken cancellationToken) =>
        Task.FromResult<RetrospectiveInput?>(null);
}
