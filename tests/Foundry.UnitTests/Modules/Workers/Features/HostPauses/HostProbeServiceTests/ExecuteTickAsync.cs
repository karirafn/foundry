using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Features.DispatchPauses;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Settings.Features;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.HostPauses;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.HostProbe;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.Modules.Workers.Features.Publisher.Publish;
using Foundry.Modules.Workers.Features.Publisher.Rebase;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

using Foundry.UnitTests.Modules.Settings.Features;

namespace Foundry.UnitTests.Modules.Workers.Features.HostPauses.HostProbeServiceTests;

public sealed class ExecuteTickAsync : IAsyncDisposable
{
    private static readonly DateTimeOffset PausedAt = new(2026, 11, 13, 7, 39, 0, TimeSpan.Zero);
    private static readonly TimeSpan FirstProbeTimeout = TimeSpan.FromSeconds(5);

    private readonly SqliteConnection _connection;
    private readonly BlockingPublisher _publisher = new();
    private readonly ServiceProvider _services;

    public ExecuteTickAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        ServiceCollection services = new();
        services.AddDbContext<FoundryDbContext>(options => options.UseSqlite(_connection));
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<FoundryDbContext>());
        services.AddScoped<IDispatchPauseQueries, DispatchPauseQueries>();
        services.AddScoped<IGlobalSettingsQueries, GlobalSettingsQueries>();
        services.AddSingleton<IWebhookIngressProbe>(new StubWebhookIngressProbe());
        OneRepositoryPerHost repositories = new();
        services.AddSingleton<IHostRepositoryQueries>(repositories);
        services.AddSingleton<IRepositoryDispatchQueries>(repositories);
        services.AddSingleton<IPublisher>(_publisher);
        services.AddSingleton<ISystemNotificationBroadcaster>(new CapturingSystemNotificationBroadcaster());
        services.AddSingleton<TimeProvider>(new FixedTimeProvider(PausedAt.AddMinutes(2)));
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddScoped<HostProber>();
        _services = services.BuildServiceProvider();

        using IServiceScope scope = _services.CreateScope();
        FoundryDbContext db = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        db.Database.EnsureCreated();
        DispatchPause settings = DispatchPause.Create();
        settings.PauseHost("due.example.test", PausedAt);
        settings.PauseHost("later.example.test", PausedAt.AddMinutes(5));
        db.Set<DispatchPause>().Add(settings);
        db.SaveChanges();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _publisher.Release();
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WhenAHostsProbeIsDue_ProbesOnlyThatHost()
    {
        // Arrange
        _publisher.Release();
        HostProbeService sut = BuildService();

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        _publisher.ProbedHosts.ShouldBe(["due.example.test"]);
    }

    [Fact]
    public async Task WhenTwoTicksOverlap_OnlyOneProbeRunsForTheHost()
    {
        // Arrange
        HostProbeService sut = BuildService();
        Task first = sut.ExecuteTickAsync(TestContext.Current.CancellationToken);
        await _publisher.FirstProbeStarted.WaitAsync(FirstProbeTimeout, TestContext.Current.CancellationToken);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);
        _publisher.Release();
        await first;

        // Assert
        _publisher.ProbedHosts.ShouldBe(["due.example.test"]);
    }

    private HostProbeService BuildService() => new(
        _services.GetRequiredService<IServiceScopeFactory>(),
        _services.GetRequiredService<TimeProvider>(),
        NullLogger<HostProbeService>.Instance);

    private sealed class OneRepositoryPerHost : IHostRepositoryQueries, IRepositoryDispatchQueries
    {
        private readonly Dictionary<string, MonitoredRepositoryId> _repositories = new(StringComparer.Ordinal);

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

        public Task<RepositoryDispatchInfo?> GetDispatchInfoAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken)
        {
            lock (_repositories)
            {
                string host = _repositories.Single(entry => entry.Value == repositoryId).Key;
                return Task.FromResult<RepositoryDispatchInfo?>(new RepositoryDispatchInfo(
                    "owner/repo",
                    new Uri($"https://{host}/owner/repo.git"),
                    "glpat_token",
                    new WorkerProvider.GitLab(),
                    $"https://{host}/api/v4/projects/x/issues",
                    host));
            }
        }

        public Task<IReadOnlyList<MonitoredRepositoryId>> GetRepositoryIdsOnHostAsync(string host, CancellationToken cancellationToken)
        {
            lock (_repositories)
            {
                if (!_repositories.TryGetValue(host, out MonitoredRepositoryId id))
                {
                    id = MonitoredRepositoryId.New();
                    _repositories[host] = id;
                }

                return Task.FromResult<IReadOnlyList<MonitoredRepositoryId>>([id]);
            }
        }
    }

    /// <summary>Holds every probe until released, recording the host of each probed repository.</summary>
    private sealed class BlockingPublisher : IPublisher
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _firstProbeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<string> _probedHosts = [];

        public Task FirstProbeStarted => _firstProbeStarted.Task;

        public IReadOnlyList<string> ProbedHosts
        {
            get
            {
                lock (_probedHosts)
                {
                    return [.. _probedHosts];
                }
            }
        }

        public void Release() => _release.TrySetResult();

        public async Task<HostProbeOutcome> ProbeAsync(HostProbeRequest request, CancellationToken cancellationToken)
        {
            lock (_probedHosts)
            {
                _probedHosts.Add(request.CloneUrl.Host);
            }

            _firstProbeStarted.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            return new HostProbeOutcome.Unreachable("dns");
        }

        public Task<AuditPrepareOutcome> PrepareAuditAsync(AuditPrepareRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<PrepareOutcome> PrepareAsync(PrepareRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<RebaseOutcome> RebaseAsync(RebaseRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Foundry.Modules.Workers.Features.Publisher.Restore.RestoreOutcome> RestoreAsync(
            Foundry.Modules.Workers.Features.Publisher.Restore.RestoreRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
