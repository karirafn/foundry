using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Features.DockerAvailability;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Rebasing;
using Foundry.Shared;
using Foundry.UnitTests.Fakes.Monitoring;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.UnitTests.Modules.Workers.Features.Rebasing.BranchRebaserTests;

/// <summary>Hosts <see cref="BranchRebaser"/> as production does: each rebase resolves its own scope.</summary>
internal sealed class RebaserTestHost : IAsyncDisposable
{
    public const string Host = "github.com";

    public static readonly string Token = string.Concat("ghp", "_rebaser_token");

    public static readonly Uri CloneUrl = new("https://github.com/owner/repo.git");

    private readonly ServiceProvider _services;

    public RebaserTestHost(
        FakePublisher? publisher = null,
        RepositoryDispatchInfo? dispatchInfo = null,
        bool hasDispatchInfo = true,
        RecordingRunPublishingCommands? publishingCommands = null)
    {
        Publisher = publisher ?? new FakePublisher();
        RepositoryDispatchInfo? info = hasDispatchInfo
            ? dispatchInfo ?? new RepositoryDispatchInfo("owner/repo", CloneUrl, Token, new WorkerProvider.GitHub(), "https://api.github.com/repos/owner/repo", Host)
            : null;

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite("Data Source=:memory:")
            .Options;

        ServiceCollection services = new();
        services.AddScoped<DbContext>(_ => new FoundryDbContext(options));
        services.AddSingleton<IPublisher>(Publisher);
        services.AddSingleton<IIntegrationEventDispatcher>(Events);
        services.AddSingleton<IRepositoryDispatchQueries>(new FixedDispatchQueries(info));
        services.AddSingleton<IRunPublishingCommands>(publishingCommands ?? new RecordingRunPublishingCommands());
        services.AddSingleton<IGlobalSettingsQueries>(new StubGlobalSettingsQueries([]));
        services.AddSingleton<IDispatchPauseQueries>(Pauses);
        services.AddSingleton<ILogger<BranchRebase>>(NullLogger<BranchRebase>.Instance);
        services.AddScoped<BranchRebase>();
        _services = services.BuildServiceProvider();

        Docker.Set(true);
        Rebaser = new BranchRebaser(
            _services.GetRequiredService<IServiceScopeFactory>(),
            Docker,
            NullLogger<BranchRebaser>.Instance);
    }

    public FakePublisher Publisher { get; }

    public DockerAvailabilityState Docker { get; } = new();

    public SettablePauseQueries Pauses { get; } = new();

    public ConcurrentCapturingDispatcher Events { get; } = new();

    public BranchRebaser Rebaser { get; }

    public IReadOnlyList<BranchRebaseCompleted> Completed => [.. Events.Dispatched.OfType<BranchRebaseCompleted>()];

    public async ValueTask DisposeAsync()
    {
        Rebaser.Dispose();
        await _services.DisposeAsync();
    }

    internal sealed class FixedDispatchQueries(RepositoryDispatchInfo? info) : IRepositoryDispatchQueries
    {
        public Task<RepositoryDispatchInfo?> GetDispatchInfoAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult(info);

        public Task<WorkerNuGetConfig?> GetWorkerNuGetConfigAsync(
            MonitoredRepositoryId repositoryId,
            string runSourceToken,
            CancellationToken cancellationToken) =>
            Task.FromResult<WorkerNuGetConfig?>(null);

        public async Task<RepositoryPublishReadiness?> GetPublishReadinessAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken) =>
            await GetDispatchInfoAsync(repositoryId, cancellationToken) is { } info
                ? new RepositoryPublishReadiness(info.Host, PublishHold.None)
                : null;

        public Task<IReadOnlyList<RepositoryWaitFacts>> GetDispatchFactsAsync(
            IReadOnlyCollection<MonitoredRepositoryId> repositoryIds,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException("Dispatch wait facts are not asked here.");
    }

    internal sealed class SettablePauseQueries : IDispatchPauseQueries
    {
        public IReadOnlyList<PausedHost> PausedHosts { get; set; } = [];

        public DateTimeOffset? UsageLimitResetsAt { get; set; }

        public Task<DispatchPauseState> GetDispatchPauseStateAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new DispatchPauseState(UsageLimitResetsAt, IsDispatchPaused: false, PausedHosts));
    }

    internal sealed class ConcurrentCapturingDispatcher : IIntegrationEventDispatcher
    {
        private readonly List<IIntegrationEvent> _events = [];

        public IReadOnlyList<IIntegrationEvent> Dispatched
        {
            get
            {
                lock (_events)
                {
                    return [.. _events];
                }
            }
        }

        public Task DispatchAsync(IEnumerable<IIntegrationEvent> events, CancellationToken cancellationToken)
        {
            lock (_events)
            {
                _events.AddRange(events);
            }

            return Task.CompletedTask;
        }
    }
}
