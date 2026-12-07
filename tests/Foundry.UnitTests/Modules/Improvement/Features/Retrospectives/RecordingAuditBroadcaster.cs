using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Features.Retrospectives;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;

using Microsoft.EntityFrameworkCore;

namespace Foundry.UnitTests.Modules.Improvement.Features.Retrospectives;

/// <summary>Records every audit snapshot pushed to dashboards.</summary>
internal sealed class RecordingAuditBroadcaster : IAuditBroadcaster
{
    private readonly List<AuditSnapshot> _sent = [];

    public IReadOnlyList<AuditSnapshot> Sent => _sent;

    public Task BroadcastAsync(AuditSnapshot snapshot, CancellationToken cancellationToken)
    {
        _sent.Add(snapshot);
        return Task.CompletedTask;
    }

    /// <summary>The audit updates a handler saves through, broadcasting here; <paramref name="eligible"/> are the eligible repositories.</summary>
    public AuditUpdates UpdatesFor(DbContext dbContext, params EligibleRepository[] eligible) =>
        new(dbContext, new AuditSnapshots(new StubRepositoryEligibility(eligible)), this);

    internal sealed class StubRepositoryEligibility(IReadOnlyList<EligibleRepository> eligible) : IRepositoryEligibilityQuery
    {
        public Task<RepositoryEligibilityInfo?> GetEligibilityAsync(Guid repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult<RepositoryEligibilityInfo?>(null);

        public Task<IReadOnlyList<EligibleRepository>> GetEligibleRepositoriesAsync(
            IReadOnlyCollection<Guid> repositoryIds,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<EligibleRepository>>([.. eligible.Where(r => repositoryIds.Contains(r.Id))]);

        public Task<IReadOnlyDictionary<Guid, string>> GetEligibilityStatusesAsync(
            IReadOnlyCollection<Guid> repositoryIds,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }
}
