using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Features.Suggestions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;

using Microsoft.EntityFrameworkCore;

namespace Foundry.UnitTests.Modules.Improvement.Features.Suggestions;

/// <summary>Stands in for the SignalR hub: records every suggestion summary sent to dashboards.</summary>
internal sealed class RecordingSuggestionBroadcaster : ISuggestionBroadcaster
{
    private readonly List<SuggestionSummary> _sent = [];

    public IReadOnlyList<SuggestionSummary> Sent => _sent;

    public Task BroadcastAsync(SuggestionSummary summary, CancellationToken cancellationToken)
    {
        _sent.Add(summary);
        return Task.CompletedTask;
    }

    /// <summary>The suggestion updates a handler saves through, broadcasting here and naming repositories from <paramref name="repositories"/>.</summary>
    public SuggestionUpdates UpdatesFor(DbContext dbContext, params MonitoredRepositoryListing[] repositories) =>
        new(dbContext, new SuggestionSummaries(new StubRepositoryList(repositories)), this);

    internal sealed class StubRepositoryList(IReadOnlyList<MonitoredRepositoryListing> repositories) : IMonitoredRepositoryListQueries
    {
        public Task<IReadOnlyList<MonitoredRepositoryListing>> GetMonitoredRepositoriesAsync(CancellationToken cancellationToken) =>
            Task.FromResult(repositories);

        public Task<IReadOnlyList<MonitoredRepositoryListing>> GetRepositoriesIncludingRemovedAsync(CancellationToken cancellationToken) =>
            Task.FromResult(repositories);
    }
}
