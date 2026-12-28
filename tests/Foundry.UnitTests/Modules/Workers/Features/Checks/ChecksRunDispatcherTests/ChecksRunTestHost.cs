using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.Checks;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.DockerAvailability;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Modules.Workers.Features.Runs;
using Foundry.Modules.Workers.Infrastructure;
using Foundry.Shared;
using Foundry.UnitTests.Fakes.Monitoring;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.UnitTests.Modules.Workers.Features.Rebasing.BranchRebaserTests;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Checks.ChecksRunDispatcherTests;

/// <summary>
/// Hosts the <see cref="ChecksRunDispatcher"/>, its execution and the request and query handlers as production does,
/// over one SQLite database every scope shares. Only the checks container, the Docker boundary, is faked.
/// </summary>
internal sealed class ChecksRunTestHost : IAsyncDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    public static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    public const string Branch = "feat/7-add-checks";
    public const string Commit = "abcdefabcdefabcdefabcdefabcdefabcdefabcd";
    public const string OtherCommit = "1234512345123451234512345123451234512345";

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _services;
    private readonly SettableTime _time = new(Now);

    public ChecksRunTestHost(FakePublisher? publisher = null, StubWorkerRoleCatalogStore? roleCatalog = null)
    {
        Publisher = publisher ?? new FakePublisher();
        RepositoryDispatchInfo info = new(
            "owner/repo",
            RebaserTestHost.CloneUrl,
            RebaserTestHost.Token,
            new WorkerProvider.GitHub(),
            "https://api.github.com/repos/owner/repo",
            RebaserTestHost.Host);

        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;
        using (FoundryDbContext context = new(options))
        {
            context.Database.EnsureCreated();
        }

        ServiceCollection services = new();
        services.AddScoped<DbContext>(_ => new FoundryDbContext(options));
        services.AddSingleton<IPublisher>(Publisher);
        services.AddSingleton<IChecksContainer>(Container);
        services.AddSingleton<IIntegrationEventDispatcher>(Events);
        services.AddSingleton<IRepositoryDispatchQueries>(new RebaserTestHost.FixedDispatchQueries(info));
        services.AddSingleton<IGlobalSettingsQueries>(Settings);
        services.AddSingleton<IDispatchPauseQueries>(Pauses);
        services.AddSingleton<IWorkerRoleCatalogStore>(roleCatalog ?? StubWorkerRoleCatalogStore.With(imageTag: "foundry-worker:catalog"));
        services.AddSingleton<IWorkerHostEntryResolver>(new StubHostEntryResolver());
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton<IDockerAvailabilityState>(Docker);
        services.AddSingleton<ILogger<ChecksRunExecution>>(NullLogger<ChecksRunExecution>.Instance);
        services.AddSingleton<ILogger<ChecksRunDispatcher>>(NullLogger<ChecksRunDispatcher>.Instance);
        services.AddSingleton<ChecksRunDispatcher>();
        services.AddScoped<ChecksRunExecution>();
        services.AddScoped<IChecksRunner, ChecksRunRequests>();
        services.AddScoped<IChecksRunQueries, ChecksRunQueries>();
        services.AddScoped<IChecksRunWaitQueries, ChecksRunWaitQueries>();
        services.AddScoped<IRunSourceTokenQueries, RunSourceTokenQueries>();
        _services = services.BuildServiceProvider();

        Docker.Set(true);
    }

    public FakePublisher Publisher { get; }

    public DateTimeOffset RequestTime
    {
        get => _time.Now;
        set => _time.Now = value;
    }

    public FakeChecksContainer Container { get; } = new();

    public StubGlobalSettingsQueries Settings { get; } = new([]);

    public DockerAvailabilityState Docker { get; } = new();

    public RebaserTestHost.SettablePauseQueries Pauses { get; } = new();

    public RebaserTestHost.ConcurrentCapturingDispatcher Events { get; } = new();

    public ChecksRunDispatcher Dispatcher => _services.GetRequiredService<ChecksRunDispatcher>();

    public IReadOnlyList<ChecksRunFinished> Finished => [.. Events.Dispatched.OfType<ChecksRunFinished>()];

    public Task TickAsync() => Dispatcher.TickForTest(TestContext.Current.CancellationToken);

    public async Task<ChecksRunId> RequestAsync(string commit = Commit, int issueNumber = 7)
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IChecksRunner>()
            .RequestAsync(RepositoryId, issueNumber, Branch, commit, TestContext.Current.CancellationToken);
    }

    public async Task<ChecksRunSnapshot?> FindNewestAsync(int issueNumber = 7)
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IChecksRunQueries>()
            .FindNewestAsync(RepositoryId, issueNumber, TestContext.Current.CancellationToken);
    }

    public async Task<ChecksRunWait?> GetWaitAsync(ChecksRunId id)
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IChecksRunWaitQueries>()
            .GetWaitAsync(id, TestContext.Current.CancellationToken);
    }

    public async Task<ChecksRunAgainOutcome> RunAgainAsync(ChecksRunId id)
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IChecksRunner>()
            .RunAgainAsync(id, TestContext.Current.CancellationToken);
    }

    public async Task<ChecksRunSnapshot?> GetAsync(ChecksRunId id)
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IChecksRunQueries>()
            .GetAsync(id, TestContext.Current.CancellationToken);
    }

    public async Task<Guid?> FindLiveRunRepositoryAsync(RunSourceTokenHash hash)
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IRunSourceTokenQueries>()
            .FindLiveRunRepositoryAsync(hash, TestContext.Current.CancellationToken);
    }

    public async Task<IReadOnlyList<ChecksRun>> RowsAsync()
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DbContext>().Set<ChecksRun>()
            .AsNoTracking()
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Leaves a run in the running state with no attempt in flight, as a restart mid-run does.</summary>
    public async Task InterruptAsync()
    {
        Container.Hold();
        Task running = TickAsync();
        await Container.Started;
        Container.ThrowOnRelease();
        Container.Release();
        await running;
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private sealed class SettableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class StubHostEntryResolver : IWorkerHostEntryResolver
    {
        public Task<string> ResolveAsync(CancellationToken cancellationToken) => Task.FromResult("host.docker.internal:host-gateway");
    }
}

/// <summary>The Docker boundary: scripted attempt results, recorded requests and cleanups.</summary>
internal sealed class FakeChecksContainer : IChecksContainer
{
    private readonly Queue<ChecksAttempt> _attempts = new();
    private readonly List<ChecksContainerRequest> _requests = [];
    private TaskCompletionSource _release = CompletedSource();
    private TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _throwOnRelease;

    public IReadOnlyList<ChecksContainerRequest> Requests => _requests;

    public List<string> Calls { get; } = [];

    public List<ChecksRunId> RemovedVolumes { get; } = [];

    public Task Started => _started.Task;

    /// <summary>Runs inside the attempt, while the run is running.</summary>
    public Func<ChecksContainerRequest, Task>? During { get; set; }

    public FakeChecksContainer WithAttempts(params ChecksAttempt[] attempts)
    {
        foreach (ChecksAttempt attempt in attempts)
        {
            _attempts.Enqueue(attempt);
        }

        return this;
    }

    public void Hold()
    {
        _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public void Release() => _release.TrySetResult();

    public void ThrowOnRelease() => _throwOnRelease = true;

    public async Task<ChecksAttempt> RunAsync(ChecksContainerRequest request, CancellationToken cancellationToken)
    {
        _requests.Add(request);
        Calls.Add("run");
        _started.TrySetResult();
        await _release.Task;

        if (_throwOnRelease)
        {
            _throwOnRelease = false;
            throw new InvalidOperationException("Foundry stopped mid-run.");
        }

        if (During is { } during)
        {
            await during(request);
        }

        return _attempts.Count > 0 ? _attempts.Dequeue() : new ChecksAttempt(new ChecksRunResult.Passed(), "ok");
    }

    public Task RemoveLeftoversAsync(CancellationToken cancellationToken)
    {
        Calls.Add("remove-leftovers");
        return Task.CompletedTask;
    }

    public Task RemoveHandOffVolumeAsync(ChecksRunId runId, CancellationToken cancellationToken)
    {
        RemovedVolumes.Add(runId);
        return Task.CompletedTask;
    }

    private static TaskCompletionSource CompletedSource()
    {
        TaskCompletionSource source = new(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetResult();
        return source;
    }
}
