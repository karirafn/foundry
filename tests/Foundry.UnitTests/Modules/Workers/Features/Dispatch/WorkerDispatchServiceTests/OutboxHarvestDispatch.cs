using System.Text.Json.Nodes;

using Foundry.Modules.Credentials.Features.Usage;
using Foundry.Modules.Credentials.Contracts;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Modules.Workers.Features.Verdicts;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publishing;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Shared.Infrastructure.Outbox;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

using DomainWorkerRunFailed = Foundry.Modules.Workers.Domain.Events.WorkerRunFailed;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerDispatchServiceTests;

/// <summary>
/// Verifies that Workers module dispatch sites write their integration events to outbox_messages
/// atomically via the outbox interceptor (enqueue-before-save pattern).
/// </summary>
public sealed class OutboxHarvestDispatch : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _serviceProvider;

    public OutboxHarvestDispatch()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        _serviceProvider = BuildServiceProvider(_connection);

        using IServiceScope scope = _serviceProvider.CreateScope();
        FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        dbContext.Database.EnsureCreated();
    }

    public async ValueTask DisposeAsync()
    {
        await _serviceProvider.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static ServiceProvider BuildServiceProvider(SqliteConnection connection)
    {
        ServiceCollection services = new();

        services.AddScoped<IntegrationEventCollector>();
        services.AddScoped<OutboxSaveChangesInterceptor>();
        services.AddScoped<IIntegrationEventDispatcher, OutboxIntegrationEventDispatcher>();
        services.AddScoped<IIntegrationEventProcessor, NullIntegrationEventProcessor>();

        services.AddDbContext<FoundryDbContext>((sp, options) =>
        {
            options.UseSqlite(connection);
            options.AddInterceptors(sp.GetRequiredService<OutboxSaveChangesInterceptor>());
        });
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<FoundryDbContext>());

        services.AddScoped<IDomainEventDispatcher, DomainEventDispatcher>();
        services.AddScoped<IDomainEventHandler<DomainWorkerRunFailed>, WorkerRunFailedBridgeHandler>();

        services.AddScoped<IGlobalSettingsQueries, StubGlobalSettingsQueries>();
        services.AddScoped<IDispatchPauseQueries, StubGlobalSettingsQueries>();
        services.AddScoped<IPostExitProviderQueries, NullPostExitProviderQueries>();
        services.AddSingleton<IContainerOutputParser, NullContainerOutputParser>();
        services.AddScoped<WorkerOutcomeResolver>(sp => new WorkerOutcomeResolver(
            sp.GetRequiredService<IPostExitProviderQueries>(),
            sp.GetRequiredService<IContainerOutputParser>(),
            sp.GetServices<IVerdictOutcomeResolver>(),
            prRetryDelay: TimeSpan.Zero));
        services.AddScoped<ICredentialGate, AlwaysCanDispatchCredentialGate>();
        services.AddSingleton<IWorkerRoleCatalogStore>(StubWorkerRoleCatalogStore.With());
        services.AddScoped<IWebhookStatusQueries>(_ => new StubWebhookStatusQueries());

        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task WhenContainerCompletesSuccessfully_WorkerRunCompletedRowPersistedToOutbox()
    {
        // Arrange — seed an ActiveRun; orchestrator returns exited-with-zero status and a
        // GetMergeRequestByBranch result of "Open" so outcome resolves to Completed.
        ActiveRun activeRun = SeedActiveRun("container-harvest-complete");

        using (IServiceScope scope = _serviceProvider.CreateScope())
        {
            FoundryDbContext db = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
            db.Set<WorkerRun>().Add(activeRun);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        IWorkerOrchestrator orchestrator = new ExitedOrchestrator(exitCode: 0);
        DispatchAndPublishTicker sut = BuildService(orchestrator);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert — WorkerRunCompleted enqueued before TransitionAsync; harvest save wrote it
        using IServiceScope assertScope = _serviceProvider.CreateScope();
        FoundryDbContext assertDb = assertScope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        List<OutboxMessage> messages = await assertDb.Set<OutboxMessage>()
            .ToListAsync(TestContext.Current.CancellationToken);
        messages.ShouldContain(m => m.Type.Contains(nameof(WorkerRunCompleted)));
    }

    [Fact]
    public async Task WhenAutoResumeOccurs_DispatchResumedRowPersistedToOutbox()
    {
        // Arrange — seed DispatchPause with expired usage-limit reset time and auto-resume enabled
        using (IServiceScope seedScope = _serviceProvider.CreateScope())
        {
            FoundryDbContext seedDb = seedScope.ServiceProvider.GetRequiredService<FoundryDbContext>();
            DispatchPause pause = DispatchPause.Create();
            pause.SetUsageLimitResetsAt(DateTimeOffset.UtcNow.AddHours(-1));
            seedDb.Set<DispatchPause>().Add(pause);
            await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);

            // Force UsageLimitResetsAt to a past time in the DB (domain logic caps to future)
            DispatchPause? saved = await seedDb.Set<DispatchPause>()
                .FirstOrDefaultAsync(TestContext.Current.CancellationToken);
            saved.ShouldNotBeNull();
            seedDb.Entry(saved).Property("UsageLimitResetsAt").CurrentValue =
                DateTimeOffset.UtcNow.AddHours(-1);
            await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        IWorkerOrchestrator orchestrator = new NullOrchestrator();
        DispatchAndPublishTicker sut = BuildService(orchestrator, usePastResetsAt: true);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert — DispatchResumed enqueued before SaveChanges; harvest save wrote it
        using IServiceScope assertScope = _serviceProvider.CreateScope();
        FoundryDbContext assertDb = assertScope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        List<OutboxMessage> messages = await assertDb.Set<OutboxMessage>()
            .ToListAsync(TestContext.Current.CancellationToken);
        messages.ShouldContain(m => m.Type.Contains(nameof(DispatchResumed)));
    }

    [Fact]
    public async Task WhenWorkWaitsAndTickDispatchesCapacityAvailable_WorkerCapacityAvailableRowPersistedToOutbox()
    {
        // Arrange — no active runs; tick reaches capacity-available dispatch, then SaveChangesAsync
        IWorkerOrchestrator orchestrator = new NullOrchestrator();
        DispatchAndPublishTicker sut = BuildService(orchestrator);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert — WorkerCapacityAvailable enqueued then SaveChangesAsync harvested it
        using IServiceScope assertScope = _serviceProvider.CreateScope();
        FoundryDbContext assertDb = assertScope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        List<OutboxMessage> messages = await assertDb.Set<OutboxMessage>()
            .ToListAsync(TestContext.Current.CancellationToken);
        messages.ShouldContain(m => m.Type.Contains(nameof(WorkerCapacityAvailable)));
    }

    [Fact]
    public async Task WhenContainerExitsWithAuthInvalidReason_WorkerAuthenticationFailedRowPersistedToOutbox()
    {
        // Arrange — seed an ActiveRun; orchestrator returns exited-with-auth-invalid output
        ActiveRun activeRun = SeedActiveRun("container-harvest-auth-fail");

        using (IServiceScope scope = _serviceProvider.CreateScope())
        {
            FoundryDbContext db = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
            db.Set<WorkerRun>().Add(activeRun);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        IWorkerOrchestrator orchestrator = new ExitedOrchestrator(
            exitCode: 1,
            containerOutput: AuthInvalidOutput);
        DispatchAndPublishTicker sut = BuildService(orchestrator);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert — WorkerAuthenticationFailed enqueued then SaveChangesAsync harvested it
        using IServiceScope assertScope = _serviceProvider.CreateScope();
        FoundryDbContext assertDb = assertScope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        List<OutboxMessage> messages = await assertDb.Set<OutboxMessage>()
            .ToListAsync(TestContext.Current.CancellationToken);
        messages.ShouldContain(m => m.Type.Contains(nameof(WorkerAuthenticationFailed)));
    }

    [Fact]
    public async Task WhenContainerExitsWithCreditsExhaustedReason_WorkerCreditsExhaustedRowPersistedToOutbox()
    {
        // Arrange — seed an ActiveRun; orchestrator returns exited-with-credits-exhausted output
        ActiveRun activeRun = SeedActiveRun("container-harvest-credits-exhausted");

        using (IServiceScope scope = _serviceProvider.CreateScope())
        {
            FoundryDbContext db = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
            db.Set<WorkerRun>().Add(activeRun);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        IWorkerOrchestrator orchestrator = new ExitedOrchestrator(
            exitCode: 1,
            containerOutput: Credits429OnlyOutput);
        DispatchAndPublishTicker sut = BuildService(orchestrator);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert — WorkerCreditsExhausted enqueued then SaveChangesAsync harvested it
        using IServiceScope assertScope = _serviceProvider.CreateScope();
        FoundryDbContext assertDb = assertScope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        List<OutboxMessage> messages = await assertDb.Set<OutboxMessage>()
            .ToListAsync(TestContext.Current.CancellationToken);
        messages.ShouldContain(m => m.Type.Contains(nameof(WorkerCreditsExhausted)));
    }

    private const string AuthInvalidOutput =
        """
        Some output
        {"type":"result","api_error_status":401}
        """;

    private const string Credits429OnlyOutput =
        """
        Some output
        {"type":"result","api_error_status":429}
        """;

    private DispatchAndPublishTicker BuildService(
        IWorkerOrchestrator orchestrator,
        bool usePastResetsAt = false)
    {
        SqliteConnection connection = _connection;

        ServiceCollection services = new();
        services.AddScoped<IntegrationEventCollector>();
        services.AddScoped<OutboxSaveChangesInterceptor>();
        services.AddScoped<IIntegrationEventDispatcher, OutboxIntegrationEventDispatcher>();
        services.AddScoped<IIntegrationEventProcessor, NullIntegrationEventProcessor>();

        services.AddDbContext<FoundryDbContext>((sp, options) =>
        {
            options.UseSqlite(connection);
            options.AddInterceptors(sp.GetRequiredService<OutboxSaveChangesInterceptor>());
        });
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<FoundryDbContext>());

        services.AddScoped<IDomainEventDispatcher, DomainEventDispatcher>();
        services.AddScoped<IDomainEventHandler<DomainWorkerRunFailed>, WorkerRunFailedBridgeHandler>();

        StubGlobalSettingsQueries settingsQueries = new(usePastResetsAt ? DateTimeOffset.UtcNow.AddHours(-1) : null);
        services.AddScoped<IGlobalSettingsQueries>(_ => settingsQueries);
        services.AddScoped<IDispatchPauseQueries>(_ => settingsQueries);
        services.AddScoped<IPostExitProviderQueries, NullPostExitProviderQueries>();
        services.AddSingleton<IContainerOutputParser>(new ContainerOutputParser(NullLogger<ContainerOutputParser>.Instance, new PlanUsageWindowReader(), TimeProvider.System));
        services.AddScoped<WorkerOutcomeResolver>(sp => new WorkerOutcomeResolver(
            sp.GetRequiredService<IPostExitProviderQueries>(),
            sp.GetRequiredService<IContainerOutputParser>(),
            sp.GetServices<IVerdictOutcomeResolver>(),
            prRetryDelay: TimeSpan.Zero));
        services.AddScoped<ICredentialGate, AlwaysCanDispatchCredentialGate>();
        services.AddSingleton<IWorkerRoleCatalogStore>(StubWorkerRoleCatalogStore.With());
        services.AddScoped<IWebhookStatusQueries>(_ => new StubWebhookStatusQueries());
        services.AddSingleton<IWorkerOrchestrator>(_ => orchestrator);
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<WorkerOutcomeApplier>();
        services.AddScoped<WorkerRunPublisher>();
        services.AddSingleton<ISystemNotificationBroadcaster>(new CapturingSystemNotificationBroadcaster());
        services.AddScoped<IPublisher>(_ => new FakePublisher());
        services.AddScoped<IRepositoryDispatchQueries>(_ => StubRepositoryDispatchQueries.WithToken("ghp_test"));
        services.AddScoped<IRunPublishingCommands>(_ => new RecordingRunPublishingCommands());
        services.AddScoped<IIssueContentQueries>(_ => new StubIssueContentQueries());
        services.AddScoped<IIssueQueries>(_ => new StubIssueQueries());
        services.AddScoped<IDispatchQueueQueries, QueuedIssueWaitsDispatchQueueQueries>();
        services.AddScoped<WorkerRunMonitor>();
        services.AddWorkerVerdicts();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));

        ServiceProvider sp = services.BuildServiceProvider();
        return new DispatchAndPublishTicker(
            new WorkerDispatchService(
                sp.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<WorkerDispatchService>.Instance,
                TimeProvider.System),
            new RunPublishingService(
                sp.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<RunPublishingService>.Instance,
                TimeProvider.System));
    }

    private static ActiveRun SeedActiveRun(string containerId)
    {
        IssueId issueId = IssueId.New();
        StartingRun starting = StartingRun.Begin(issueId, WorkerRunId.New());
        return starting.Activate(
            ContainerId.From(containerId),
            BranchName.From("feat/1-test"),
            MonitoredRepositoryId.New());
    }

    // ─── Stubs ───────────────────────────────────────────────────────────────────

    private sealed class StubGlobalSettingsQueries(DateTimeOffset? usageLimitResetsAt = null)
        : IGlobalSettingsQueries, IDispatchPauseQueries
    {
        public Task<GlobalSettingsSummary?> GetSettingsAsync(CancellationToken cancellationToken)
            => Task.FromResult<GlobalSettingsSummary?>(null);

        public Task<int> GetMaxConcurrentAsync(CancellationToken cancellationToken)
            => Task.FromResult(3);

        public Task<int> GetTimeoutMinutesAsync(CancellationToken cancellationToken)
            => Task.FromResult(120);

        public Task<int> GetProbeIntervalMinutesAsync(CancellationToken cancellationToken)
            => Task.FromResult(60);

        public Task<int> GetPollIntervalSecondsAsync(CancellationToken cancellationToken)
            => Task.FromResult(30);


        public Task<TimeSpan> GetAwaitingInputReminderDelayAsync(CancellationToken cancellationToken)

            => Task.FromResult(TimeSpan.FromDays(3));


        public Task<bool> GetAutoResumeOnUsageResetAsync(CancellationToken cancellationToken)
            => Task.FromResult(true);

        public Task<DispatchPauseState> GetDispatchPauseStateAsync(CancellationToken cancellationToken)
            => Task.FromResult(new DispatchPauseState(
                usageLimitResetsAt,
                IsDispatchPaused: false,
                PausedHosts: []));

        public Task<ImageBuildStatus> GetImageBuildStatusAsync(CancellationToken cancellationToken)
            => Task.FromResult(ImageBuildStatus.Idle);

        public Task<string> GetWorkerImageTagAsync(CancellationToken cancellationToken)
            => Task.FromResult(string.Empty);

        public Task<bool> GetWorkerImageBuildEnabledAsync(CancellationToken cancellationToken)
            => Task.FromResult(false);

        public Task<bool> GetSelfImprovementEnabledAsync(CancellationToken cancellationToken)
            => Task.FromResult(true);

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

    private sealed class NullPostExitProviderQueries : IPostExitProviderQueries
    {
        public Task<Result<bool>> CreateBranchAsync(
            MonitoredRepositoryId repositoryId,
            string branchName,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<bool>.Ok(false));

        public Task<Result<MergeRequestByBranch>> GetMergeRequestByBranchAsync(
            MonitoredRepositoryId repositoryId,
            string branchName,
            CommitSha? publishedHead,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<MergeRequestByBranch>.Ok(
                new MergeRequestByBranch(MergeRequestPresence.None, null)));

        public Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
            MonitoredRepositoryId repositoryId,
            string branchName,
            CancellationToken cancellationToken)
            => Task.FromResult(Result<BranchCommitSummary>.Ok(new BranchCommitSummary(0, null)));
    }

    private sealed class NullContainerOutputParser : IContainerOutputParser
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

    private sealed class QueuedIssueWaitsDispatchQueueQueries : IDispatchQueueQueries
    {
        public Task<bool> HasDispatchCandidateAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class AlwaysCanDispatchCredentialGate : ICredentialGate
    {
        public Task<bool> CanDispatchAsync(CancellationToken cancellationToken)
            => Task.FromResult(true);
    }

    private sealed class NullIntegrationEventProcessor : IIntegrationEventProcessor
    {
        public Task ProcessAsync(Guid eventId, IIntegrationEvent @event, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class ExitedOrchestrator(
        int exitCode,
        string? containerOutput = null) : IWorkerOrchestrator
    {
        public Task<Result<ContainerId>> StartAsync(WorkerContainerSpec spec, CancellationToken cancellationToken)
            => Task.FromResult(Result<ContainerId>.Fail(new Error("Test.NoDispatch", "No dispatch")));

        public Task EnsureCredentialVolumeAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task StopAndRemoveAsync(string containerId, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<WorkerStatusProbe> GetStatusAsync(string containerId, CancellationToken cancellationToken)
            => Task.FromResult<WorkerStatusProbe>(
                new WorkerStatusProbe.Available(
                    new WorkerStatus(IsRunning: false, ExitCode: exitCode, FinishedAt: DateTimeOffset.UtcNow)));

        public Task<IReadOnlyList<(ContainerId ContainerId, WorkerRunId WorkerRunId)>> ListByLabelAsync(
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<(ContainerId, WorkerRunId)>>([]);

        public async IAsyncEnumerable<string> StreamLogsAsync(
            string containerId,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<string?> GetFullLogAsync(string containerId, CancellationToken cancellationToken)
            => Task.FromResult(containerOutput);

        public Task StopContainerAsync(string containerId, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task RemoveContainerAsync(string containerId, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task ReapOrphanedDataRootVolumesAsync(
            IReadOnlySet<WorkerRunId> activeRunIds,
            CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class NullOrchestrator : IWorkerOrchestrator
    {
        public Task<Result<ContainerId>> StartAsync(WorkerContainerSpec spec, CancellationToken cancellationToken)
            => Task.FromResult(Result<ContainerId>.Fail(new Error("Test.NoDispatch", "No dispatch")));

        public Task EnsureCredentialVolumeAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task StopAndRemoveAsync(string containerId, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<WorkerStatusProbe> GetStatusAsync(string containerId, CancellationToken cancellationToken)
            => Task.FromResult<WorkerStatusProbe>(new WorkerStatusProbe.NotFound());

        public Task<IReadOnlyList<(ContainerId ContainerId, WorkerRunId WorkerRunId)>> ListByLabelAsync(
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<(ContainerId, WorkerRunId)>>([]);

        public async IAsyncEnumerable<string> StreamLogsAsync(
            string containerId,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<string?> GetFullLogAsync(string containerId, CancellationToken cancellationToken)
            => Task.FromResult<string?>(null);

        public Task StopContainerAsync(string containerId, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task RemoveContainerAsync(string containerId, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task ReapOrphanedDataRootVolumesAsync(
            IReadOnlySet<WorkerRunId> activeRunIds,
            CancellationToken cancellationToken)
            => Task.CompletedTask;
    }
}
