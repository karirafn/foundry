using System.Text.Json.Nodes;

using Foundry.Modules.Credentials.Contracts;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Settings.Domain.ValueObjects;
using Foundry.Modules.Workers;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.Modules.Workers.Features.Verdicts;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publishing;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.WebApi.Persistence;

using DomainWorkerRunFailed = Foundry.Modules.Workers.Domain.Events.WorkerRunFailed;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerDispatchServiceTests;

#pragma warning disable CA1001 // WorkerDispatchServiceTestBase implements IAsyncDisposable for connection cleanup.

public abstract class WorkerDispatchServiceTestBase : IAsyncDisposable
{
    private readonly SqliteConnection _connection;

    protected WorkerDispatchServiceTestBase()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();
    }

    public async ValueTask DisposeAsync()
    {
        await DisposeAsyncCore();
        await _connection.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    protected virtual ValueTask DisposeAsyncCore() => ValueTask.CompletedTask;

    internal FoundryDbContext CreateDbContext()
    {
        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;
        return new FoundryDbContext(options);
    }

    internal ActiveRun SeedActiveRun(
        string containerId = "container-123",
        string branchName = "feat/1-default",
        MonitoredRepositoryId? monitoredRepositoryId = null)
    {
        using FoundryDbContext db = CreateDbContext();
        IssueId issueId = IssueId.New();
        StartingRun starting = StartingRun.Begin(issueId, WorkerRunId.New());
        ActiveRun activeRun = starting.Activate(
            ContainerId.From(containerId),
            BranchName.From(branchName),
            monitoredRepositoryId ?? MonitoredRepositoryId.New());
        db.Set<WorkerRun>().Add(activeRun);
        db.SaveChanges();
        return activeRun;
    }

    internal DispatchAndPublishTicker BuildService(
        IWorkerOrchestrator orchestrator,
        IIntegrationEventDispatcher? integrationEventDispatcher = null,
        IIntegrationEventProcessor? integrationEventProcessor = null,
        IGlobalSettingsQueries? settingsQueries = null,
        IDispatchPauseQueries? dispatchPauseQueries = null,
        IPostExitProviderQueries? postExitProviderQueries = null,
        IContainerOutputParser? containerOutputParser = null,
        ICredentialGate? credentialGate = null,
        IDomainEventDispatcher? domainEventDispatcher = null,
        CapturingLogger? logger = null,
        TimeProvider? timeProvider = null,
        IWorkerRoleCatalogStore? roleCatalog = null,
        FakePublisher? publisher = null,
        RecordingRunPublishingCommands? runPublishingCommands = null,
        IRepositoryDispatchQueries? repositoryDispatchQueries = null,
        IDispatchQueueQueries? dispatchQueueQueries = null)
    {
        TimeProvider resolvedTimeProvider = timeProvider ?? TimeProvider.System;
        SqliteConnection connection = _connection;

        ServiceCollection services = new();
        services.AddScoped<FoundryDbContext>(_ =>
        {
            DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
                .UseSqlite(connection)
                .Options;
            return new FoundryDbContext(options);
        });
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<FoundryDbContext>());

        if (domainEventDispatcher is not null)
        {
            // Allow the caller to inject a capturing dispatcher; still register the bridge handler
            // so WorkerRunFailed domain events can reach the integration event dispatcher.
            services.AddScoped<IDomainEventDispatcher>(_ => domainEventDispatcher);
        }
        else
        {
            // Use the real DomainEventDispatcher so that the WorkerRunFailedBridgeHandler
            // can route domain WorkerRunFailed events to the integration event dispatcher.
            services.AddScoped<IDomainEventDispatcher, DomainEventDispatcher>();
        }

        services.AddScoped<IDomainEventHandler<DomainWorkerRunFailed>, WorkerRunFailedBridgeHandler>();
        services.AddScoped<IIntegrationEventDispatcher>(
            _ => integrationEventDispatcher ?? new NullIntegrationEventDispatcher());
        services.AddScoped<IIntegrationEventProcessor>(
            _ => integrationEventProcessor ?? new NullIntegrationEventProcessor());
        services.AddScoped<IWorkerOrchestrator>(_ => orchestrator);
        services.AddScoped<IGlobalSettingsQueries>(
            _ => settingsQueries ?? new StubGlobalSettingsQueries(maxConcurrent: 3, timeoutMinutes: 120));
        services.AddScoped<IDispatchPauseQueries>(_ => dispatchPauseQueries ?? new NullDispatchPauseQueries());
        services.AddScoped<IPostExitProviderQueries>(
            _ => postExitProviderQueries ?? new StubPostExitProviderQueries(hasCommits: false));
        services.AddSingleton<IContainerOutputParser>(
            _ => containerOutputParser ?? new NullContainerOutputParser());

        // Register WorkerOutcomeResolver with zero PR retry delay so unit tests do not sleep.
        services.AddScoped<WorkerOutcomeResolver>(sp => new WorkerOutcomeResolver(
            sp.GetRequiredService<IPostExitProviderQueries>(),
            sp.GetRequiredService<IContainerOutputParser>(),
            sp.GetServices<IVerdictOutcomeResolver>(),
            prRetryDelay: TimeSpan.Zero));

        services.AddScoped<ICredentialGate>(_ => credentialGate ?? new AlwaysCanDispatchCredentialGate());
        services.AddSingleton<IWorkerRoleCatalogStore>(roleCatalog ?? StubWorkerRoleCatalogStore.With());

        services.AddSingleton(resolvedTimeProvider);
        services.AddScoped<WorkerOutcomeApplier>();
        services.AddScoped<WorkerRunMonitor>();
        services.AddScoped<WorkerRunPublisher>();
        services.AddSingleton<ISystemNotificationBroadcaster>(new CapturingSystemNotificationBroadcaster());
        services.AddScoped<IPublisher>(_ => publisher ?? new FakePublisher());
        services.AddScoped<IRepositoryDispatchQueries>(
            _ => repositoryDispatchQueries ?? StubRepositoryDispatchQueries.WithToken("ghp_test"));
        services.AddScoped<IRunPublishingCommands>(_ => runPublishingCommands ?? new RecordingRunPublishingCommands());
        services.AddScoped<IIssueContentQueries>(_ => new StubIssueContentQueries());
        services.AddScoped<IIssueQueries>(_ => new StubIssueQueries());
        services.AddScoped<IDispatchQueueQueries>(_ => dispatchQueueQueries ?? new StubDispatchQueueQueries(hasCandidate: true));
        services.AddWorkerVerdicts();
        services.AddSingleton<ILogger<WorkerOutcomeApplier>>(CreateLogger<WorkerOutcomeApplier>(logger));
        services.AddSingleton<ILogger<WorkerRunMonitor>>(CreateLogger<WorkerRunMonitor>(logger));
        services.AddSingleton<ILogger<WorkerRunPublisher>>(CreateLogger<WorkerRunPublisher>(logger));

        ServiceProvider sp = services.BuildServiceProvider();

        ILogger<WorkerDispatchService> serviceLogger = CreateLogger<WorkerDispatchService>(logger);

        return new DispatchAndPublishTicker(
            new WorkerDispatchService(sp.GetRequiredService<IServiceScopeFactory>(), serviceLogger, resolvedTimeProvider),
            new RunPublishingService(
                sp.GetRequiredService<IServiceScopeFactory>(),
                CreateLogger<RunPublishingService>(logger),
                resolvedTimeProvider));
    }

    private static ILogger<T> CreateLogger<T>(CapturingLogger? logger)
        => logger is not null
            ? new CapturingLoggerAdapter<T>(logger)
            : NullLogger<T>.Instance;

    /// <summary>
    /// Adapts a non-generic <see cref="CapturingLogger"/> to <see cref="ILogger{T}"/>
    /// so services that depend on a typed logger can be constructed with a capturing logger.
    /// </summary>
    private sealed class CapturingLoggerAdapter<T>(CapturingLogger inner) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ((ILogger)inner).Log(logLevel, eventId, state, exception, formatter);
        }
    }

    /// <summary>
    /// Scriptable stub for <see cref="IPostExitProviderQueries"/>.
    /// <para>
    /// <paramref name="hasCommits"/> — when <c>true</c>, <see cref="GetBranchCommitSummaryAsync"/>
    /// returns a summary with <c>CommitCount = 1</c>; otherwise <c>CommitCount = 0</c>.
    /// </para>
    /// <para>
    /// <paramref name="mergeRequest"/> — when set, <see cref="GetMergeRequestByBranchAsync"/>
    /// returns this value; otherwise returns <see cref="MergeRequestPresence.None"/>.
    /// </para>
    /// <para>
    /// <paramref name="mergeRequestError"/> — when set, <see cref="GetMergeRequestByBranchAsync"/>
    /// returns this failure instead.
    /// </para>
    /// <para>
    /// <paramref name="hasCommitsError"/> — when set, <see cref="GetBranchCommitSummaryAsync"/> returns
    /// this failure (use <see cref="ErrorKind.NotFound"/> to signal a deleted branch).
    /// </para>
    /// </summary>
    protected sealed class StubPostExitProviderQueries(
        bool hasCommits = false,
        MergeRequestByBranch? mergeRequest = null,
        Error? mergeRequestError = null,
        Error? hasCommitsError = null) : IPostExitProviderQueries
    {
        public List<CommitSha?> PublishedHeadsLookedUp { get; } = [];

        public Task<Result<bool>> CreateBranchAsync(
            MonitoredRepositoryId repositoryId,
            string branchName,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<bool>.Ok(true));

        public Task<Result<MergeRequestByBranch>> GetMergeRequestByBranchAsync(
            MonitoredRepositoryId repositoryId,
            string branchName,
            CommitSha? publishedHead,
            CancellationToken cancellationToken)
        {
            PublishedHeadsLookedUp.Add(publishedHead);

            if (mergeRequestError is not null)
            {
                return Task.FromResult(Result<MergeRequestByBranch>.Fail(mergeRequestError));
            }

            MergeRequestByBranch result = mergeRequest
                ?? new MergeRequestByBranch(MergeRequestPresence.None, null);
            return Task.FromResult(Result<MergeRequestByBranch>.Ok(result));
        }

        public Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
            MonitoredRepositoryId repositoryId,
            string branchName,
            CancellationToken cancellationToken)
        {
            if (hasCommitsError is not null)
            {
                return Task.FromResult(Result<BranchCommitSummary>.Fail(hasCommitsError));
            }

            BranchCommitSummary summary = hasCommits
                ? new BranchCommitSummary(1, "sha")
                : new BranchCommitSummary(0, null);
            return Task.FromResult(Result<BranchCommitSummary>.Ok(summary));
        }
    }

    protected sealed class NullIntegrationEventDispatcher : IIntegrationEventDispatcher
    {
        public Task DispatchAsync(IEnumerable<IIntegrationEvent> events, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    protected sealed class CapturingIntegrationEventDispatcher : IIntegrationEventDispatcher
    {
        private readonly List<IIntegrationEvent> _captured = [];

        public IReadOnlyList<IIntegrationEvent> Captured => _captured;

        public Task DispatchAsync(IEnumerable<IIntegrationEvent> events, CancellationToken cancellationToken)
        {
            _captured.AddRange(events);
            return Task.CompletedTask;
        }
    }

    protected sealed class NullIntegrationEventProcessor : IIntegrationEventProcessor
    {
        public Task ProcessAsync(Guid eventId, IIntegrationEvent @event, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    protected sealed class CapturingIntegrationEventProcessor : IIntegrationEventProcessor
    {
        private readonly List<IIntegrationEvent> _captured = [];

        public IReadOnlyList<IIntegrationEvent> Captured => _captured;

        public Task ProcessAsync(Guid eventId, IIntegrationEvent @event, CancellationToken cancellationToken)
        {
            _captured.Add(@event);
            return Task.CompletedTask;
        }
    }

    internal sealed class NullContainerOutputParser : IContainerOutputParser
    {
        public ContainerOutputParseResult Parse(string? log)
            => new ContainerOutputParseResult.NormalExit();

        public RunResultSummary? ParseRunResultSummary(string? log) => null;

        public JsonObject? ParseStructuredOutput(string? log) => null;

        public Toolchain? ParseToolchain(string? fullLog) => null;

        public LanguageLoads? ParseLanguageRules(string? fullLog) => null;

        public ClaudeSignaled? ParseClaudeSignaled(string? log) => null;

        public bool HasEntrypointEnd(string? containerOutput) => false;

        public RunPlanUsage? ParsePlanUsage(string? fullLog) => null;
    }

    protected sealed class StubDispatchQueueQueries(bool hasCandidate) : IDispatchQueueQueries
    {
        public int CallCount { get; private set; }

        public Task<bool> HasDispatchCandidateAsync(CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(hasCandidate);
        }
    }

    protected sealed class StubGlobalSettingsQueries(
        int maxConcurrent = 3,
        int timeoutMinutes = 120,
        bool selfImprovementEnabled = true)
        : IGlobalSettingsQueries
    {
        public Task<GlobalSettingsSummary?> GetSettingsAsync(CancellationToken cancellationToken)
            => Task.FromResult<GlobalSettingsSummary?>(null);

        public Task<int> GetMaxConcurrentAsync(CancellationToken cancellationToken)
            => Task.FromResult(maxConcurrent);

        public Task<int> GetTimeoutMinutesAsync(CancellationToken cancellationToken)
            => Task.FromResult(timeoutMinutes);

        public Task<int> GetProbeIntervalMinutesAsync(CancellationToken cancellationToken)
            => Task.FromResult(60);

        public Task<int> GetPollIntervalSecondsAsync(CancellationToken cancellationToken)
            => Task.FromResult(30);


        public Task<TimeSpan> GetAwaitingInputReminderDelayAsync(CancellationToken cancellationToken)

            => Task.FromResult(TimeSpan.FromDays(3));


        public Task<bool> GetAutoResumeOnUsageResetAsync(CancellationToken cancellationToken)
            => Task.FromResult(true);

        public Task<ImageBuildStatus> GetImageBuildStatusAsync(CancellationToken cancellationToken)
            => Task.FromResult(ImageBuildStatus.Idle);

        public Task<string> GetWorkerImageTagAsync(CancellationToken cancellationToken)
            => Task.FromResult(string.Empty);

        public Task<bool> GetWorkerImageBuildEnabledAsync(CancellationToken cancellationToken)
            => Task.FromResult(false);

        public Task<bool> GetSelfImprovementEnabledAsync(CancellationToken cancellationToken)
            => Task.FromResult(selfImprovementEnabled);

        public Task<FoundryRepositorySetting> GetFoundryRepositoryIdAsync(CancellationToken cancellationToken)
            => Task.FromResult<FoundryRepositorySetting>(new FoundryRepositorySetting.Unset());

        public Task<IReadOnlyList<string>> GetSettingsAtDefaultAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<bool> GetNestedDockerEnabledAsync(CancellationToken cancellationToken)
            => Task.FromResult(false);

        public Task<WorkerResourceLimitsSnapshot> GetWorkerResourceLimitsAsync(CancellationToken cancellationToken)
            => Task.FromResult(new WorkerResourceLimitsSnapshot(8192, 2.0, 512));

        public Task<ClaudeCodeSettingsSnapshot> GetClaudeCodeSettingsAsync(CancellationToken cancellationToken)

            => Task.FromResult(new ClaudeCodeSettingsSnapshot([]));

        public Task<IReadOnlyList<string>> GetAllowedProviderHostsAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class AlwaysCanDispatchCredentialGate : ICredentialGate
    {
        public Task<bool> CanDispatchAsync(CancellationToken cancellationToken)
            => Task.FromResult(true);
    }
}
