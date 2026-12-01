using Foundry.Modules.Credentials.Contracts;
using Foundry.Modules.Credentials.Contracts.Queries;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Settings.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed class ConsumesReservation : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly StubWorkerOrchestrator _orchestrator = new(succeeds: true, containerId: "container-default");
    private readonly StubPostExitProviderQueries _providerQueries = new();

    public ConsumesReservation()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private ClaimedRunPipeline BuildHandler()
    {
        return new ClaimedRunPipeline(
            _dbContext,
            _orchestrator,
            new FakePublisher(),
            new NullDomainEventDispatcher(),
            new CapturingIntegrationEventDispatcher(),
            new StubGlobalSettingsQueries(),
            new StubCredentialQueries(("ANTHROPIC_API_KEY", "test-api-key")),
            _providerQueries,
            new StubFailingJobLogQueries(),
            StubWorkerRoleCatalogStore.With(),
            StubRepositoryDispatchQueries.WithToken("ghp_test_token"),
            new StubIssueContentQueries(),
            new StubTrackerContextQueries(),
            new CapturingSystemNotificationBroadcaster(),
            new StubWorkerHostEntryResolver(),
            NullLogger<WorkerRunStart>.Instance);
    }

    private static IssueClaimed BuildEvent(WorkerRunId workerRunId)
    {
        ClaimedIssueDispatch dispatch = new(
            IssueId.New(),
            workerRunId,
            42,
            "Test Issue",
            "owner/repo",
            new Uri("https://github.com/owner/repo.git"),
            BranchName.From("feat/42-test-issue"),
            MonitoredRepositoryId.New(),
            new WorkerProvider.GitHub(),
            new DispatchContext.Fresh("feat/42-test-issue"),
            "https://api.github.com/repos/owner/repo/issues/42");
        return new IssueClaimed(dispatch);
    }

    [Fact]
    public async Task WhenReservationExists_DeletesReservationAndCreatesStartingRun()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        DispatchReservation reservation = new DispatchReservationBuilder()
            .WithWorkerRunId(workerRunId)
            .Build();
        _dbContext.Set<DispatchReservation>().Add(reservation);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        ClaimedRunPipeline sut = BuildHandler();
        IssueClaimed @event = BuildEvent(workerRunId);

        // Act
        await sut.HandleAsync(@event, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert — reservation deleted AND run exists (post-conditions of one save)
        _dbContext.ShouldSatisfyAllConditions(
            () => _dbContext.Set<DispatchReservation>()
                .Any()
                .ShouldBeFalse(),
            () => _dbContext.Set<WorkerRun>()
                .Any(r => r.Id == workerRunId)
                .ShouldBeTrue());
    }

    [Fact]
    public async Task WhenNoReservationExists_CreatesStartingRunWithoutError()
    {
        // Arrange — no reservation seeded (redelivery / already swept scenario)
        WorkerRunId workerRunId = WorkerRunId.New();
        ClaimedRunPipeline sut = BuildHandler();
        IssueClaimed @event = BuildEvent(workerRunId);

        // Act
        await sut.HandleAsync(@event, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert — run created, no reservation row, no exception thrown
        _dbContext.ShouldSatisfyAllConditions(
            () => _dbContext.Set<DispatchReservation>()
                .Any()
                .ShouldBeFalse(),
            () => _dbContext.Set<WorkerRun>()
                .Any(r => r.Id == workerRunId)
                .ShouldBeTrue());
    }

    [Fact]
    public async Task WhenStartingRunAlreadyExists_DoesNotCreateBranchOrStartContainer()
    {
        // Arrange — a prior delivery crashed right after its first save, leaving a bare StartingRun
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueClaimed @event = BuildEvent(workerRunId);
        _dbContext.Set<WorkerRun>().Add(StartingRun.Begin(@event.Dispatch.IssueId, workerRunId));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        ClaimedRunPipeline sut = BuildHandler();

        // Act
        await sut.HandleAsync(@event, TestContext.Current.CancellationToken);

        // Assert
        _dbContext.ShouldSatisfyAllConditions(
            () => _providerQueries.CreateBranchCalls.ShouldBe(0),
            () => _orchestrator.StartCalls.ShouldBe(0));
    }

    [Fact]
    public async Task WhenRunAlreadyExists_DoesNotCreateBranchOrStartContainer()
    {
        // Arrange — a prior delivery committed the StartingRun but never recorded completion
        WorkerRunId workerRunId = WorkerRunId.New();
        IssueClaimed @event = BuildEvent(workerRunId);
        ClaimedRunPipeline sut = BuildHandler();
        await sut.HandleAsync(@event, TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        int branchCallsAfterFirstDelivery = _providerQueries.CreateBranchCalls;
        int startCallsAfterFirstDelivery = _orchestrator.StartCalls;

        // Act
        await sut.HandleAsync(@event, TestContext.Current.CancellationToken);

        // Assert
        _dbContext.ShouldSatisfyAllConditions(
            () => _providerQueries.CreateBranchCalls.ShouldBe(branchCallsAfterFirstDelivery),
            () => _orchestrator.StartCalls.ShouldBe(startCallsAfterFirstDelivery));
    }

    private sealed class StubWorkerOrchestrator(bool succeeds, string? containerId = null) : IWorkerOrchestrator
    {
        public int StartCalls { get; private set; }

        public Task<Result<ContainerId>> StartAsync(WorkerContainerSpec spec, CancellationToken cancellationToken)
        {
            StartCalls++;
            Result<ContainerId> result = succeeds
                ? Result<ContainerId>.Ok(ContainerId.From(containerId ?? "default-container"))
                : Result<ContainerId>.Fail(new Error("Orchestrator.StartFailed", "Start failed"));
            return Task.FromResult(result);
        }

        public Task EnsureCredentialVolumeAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task StopAndRemoveAsync(string containerId, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<WorkerStatusProbe> GetStatusAsync(string containerId, CancellationToken cancellationToken)
            => Task.FromResult<WorkerStatusProbe>(
                new WorkerStatusProbe.Available(new WorkerStatus(IsRunning: true, ExitCode: null, FinishedAt: null)));

        public async IAsyncEnumerable<string> StreamLogsAsync(
            string containerId,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<IReadOnlyList<(ContainerId ContainerId, WorkerRunId WorkerRunId)>> ListByLabelAsync(
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<(ContainerId, WorkerRunId)>>([]);

        public Task<string?> GetFullLogAsync(string containerId, CancellationToken cancellationToken)
            => Task.FromResult<string?>(null);

        public Task<string?> GetLogsAsync(string containerId, int tailLines, CancellationToken cancellationToken)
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

    private sealed class StubCredentialQueries(
        (string Key, string Value)? authVar,
        bool settingsExist = true) : ICredentialQueries
    {
        public Task<string?> GetAuthModeAsync(CancellationToken cancellationToken)
        {
            if (!settingsExist)
            {
                return Task.FromResult<string?>(null);
            }

            string? mode = authVar is not null ? "ApiKey" : "OAuth";
            return Task.FromResult<string?>(mode);
        }

        public Task<(string Key, string Value)?> GetAuthEnvironmentVariableAsync(CancellationToken cancellationToken)
            => Task.FromResult(authVar);

        public Task<bool> IsValidAsync(CancellationToken cancellationToken)
            => Task.FromResult(settingsExist);

        public Task<ClaudeAccountSummary?> GetSummaryAsync(CancellationToken cancellationToken)
            => Task.FromResult<ClaudeAccountSummary?>(null);
    }

    private sealed class StubGlobalSettingsQueries : IGlobalSettingsQueries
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

    private sealed class StubPostExitProviderQueries : IPostExitProviderQueries
    {
        public int CreateBranchCalls { get; private set; }

        public Task<Result<bool>> CreateBranchAsync(
            MonitoredRepositoryId repositoryId,
            string branchName,
            CancellationToken cancellationToken)
        {
            CreateBranchCalls++;
            return Task.FromResult(Result<bool>.Ok(true));
        }

        public Task<Result<MergeRequestByBranch>> GetMergeRequestByBranchAsync(
            MonitoredRepositoryId repositoryId,
            string branchName,
            CommitSha? publishedHead,
            CancellationToken cancellationToken)
            => Task.FromResult(
                Result<MergeRequestByBranch>.Ok(new MergeRequestByBranch(MergeRequestPresence.None, null)));

        public Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
            MonitoredRepositoryId repositoryId,
            string branchName,
            CancellationToken cancellationToken)
            => Task.FromResult(
                Result<BranchCommitSummary>.Fail(new Error("Provider.NoCommit", "No commit found")));
    }
}
