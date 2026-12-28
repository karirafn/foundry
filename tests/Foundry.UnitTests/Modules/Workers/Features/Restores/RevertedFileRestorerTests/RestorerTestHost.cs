using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.DockerAvailability;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Restores;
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

namespace Foundry.UnitTests.Modules.Workers.Features.Restores.RevertedFileRestorerTests;

/// <summary>
/// Hosts the <see cref="RevertedFileRestorer"/> and its request handler as production does, over one SQLite database
/// every scope shares: each request and each restore resolves its own scope.
/// </summary>
internal sealed class RestorerTestHost : IAsyncDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _services;

    public RestorerTestHost(FakePublisher? publisher = null, bool hasDispatchInfo = true, RecordingRunPublishingCommands? publishingCommands = null)
    {
        Publisher = publisher ?? new FakePublisher();
        RepositoryDispatchInfo? info = hasDispatchInfo
            ? new RepositoryDispatchInfo(
                "owner/repo",
                RebaserTestHost.CloneUrl,
                RebaserTestHost.Token,
                new WorkerProvider.GitHub(),
                "https://api.github.com/repos/owner/repo",
                RebaserTestHost.Host)
            : null;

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
        services.AddSingleton<IIntegrationEventDispatcher>(Events);
        services.AddSingleton<IRepositoryDispatchQueries>(new RebaserTestHost.FixedDispatchQueries(info));
        services.AddSingleton<IRunPublishingCommands>(publishingCommands ?? new RecordingRunPublishingCommands());
        services.AddSingleton<IGlobalSettingsQueries>(new StubGlobalSettingsQueries([]));
        services.AddSingleton<IDispatchPauseQueries>(Pauses);
        services.AddSingleton<TimeProvider>(new FixedTime(Now));
        services.AddSingleton<ILogger<RevertedFileRestore>>(NullLogger<RevertedFileRestore>.Instance);
        services.AddSingleton<IDockerAvailabilityState>(Docker);
        services.AddSingleton<ILogger<RevertedFileRestorer>>(NullLogger<RevertedFileRestorer>.Instance);
        services.AddSingleton<RevertedFileRestorer>();
        services.AddScoped<RevertedFileRestore>();
        services.AddScoped<IRevertedFileRestorer, RevertedFileRestoreRequests>();
        _services = services.BuildServiceProvider();

        Docker.Set(true);
    }

    public FakePublisher Publisher { get; }

    public DockerAvailabilityState Docker { get; } = new();

    public RebaserTestHost.SettablePauseQueries Pauses { get; } = new();

    public RebaserTestHost.ConcurrentCapturingDispatcher Events { get; } = new();

    public RevertedFileRestorer Restorer => _services.GetRequiredService<RevertedFileRestorer>();

    public IServiceScopeFactory ScopeFactory => _services.GetRequiredService<IServiceScopeFactory>();

    public IReadOnlyList<RevertedFilesRestoreCompleted> Completed => [.. Events.Dispatched.OfType<RevertedFilesRestoreCompleted>()];

    /// <summary>Sends a request through <see cref="IRevertedFileRestorer"/> in its own scope, as a caller's handler does.</summary>
    public async Task<RevertedFileRestoreId> RequestAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        string branchName,
        string expectedHeadSha,
        IReadOnlyList<RevertedFileRestoreFile> files)
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IRevertedFileRestorer>()
            .RequestAsync(repositoryId, issueNumber, branchName, expectedHeadSha, files, TestContext.Current.CancellationToken);
    }

    public async Task<IReadOnlyList<PendingRestore>> RowsAsync()
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DbContext>().Set<PendingRestore>()
            .AsNoTracking()
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
