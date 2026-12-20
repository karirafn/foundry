using Foundry.Modules.Credentials.Features.Usage;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Shared;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerDispatchServiceTests;

/// <summary>
/// Tests for the DispatchPaused integration event dispatched when a usage limit is newly persisted.
/// DispatchPaused has only a SignalR broadcast consumer — it is delivered directly via
/// IIntegrationEventProcessor rather than routed through the durable outbox.
/// </summary>
public sealed class DispatchPausedEventDispatch : WorkerDispatchServiceTestBase
{
    private static readonly string UsageLimitedFutureOutput =
        $$"""
        Some prior output
        {"type":"result","terminal_reason":"blocking_limit","result":"resets at {{DateTimeOffset.UtcNow.AddDays(3):yyyy-MM-ddTHH:mm:ssZ}}"}
        """;

    private const string UsageLimitedPastOutput =
        """
        Some prior output
        {"type":"result","terminal_reason":"blocking_limit","result":"resets at 2000-01-01T00:00:00Z"}
        """;

    private void SeedDispatchPause(DateTimeOffset? usageLimitResetsAt = null)
    {
        using FoundryDbContext db = CreateDbContext();
        DispatchPause settings = DispatchPause.Create();

        if (usageLimitResetsAt.HasValue)
        {
            settings.SetUsageLimitResetsAt(usageLimitResetsAt.Value);
        }

        db.Set<DispatchPause>().Add(settings);
        db.SaveChanges();
    }

    private DispatchAndPublishTicker BuildServiceWithParser(
        string? containerLogs,
        WorkerStatus exitedStatus,
        IIntegrationEventProcessor? integrationEventProcessor = null)
    {
        IContainerOutputParser outputParser = new ContainerOutputParser(NullLogger<ContainerOutputParser>.Instance, new PlanUsageWindowReader(), TimeProvider.System);
        ExitedWorkerOrchestrator orchestrator = new(exitedStatus, containerLogs);

        return BuildService(
            orchestrator,
            integrationEventProcessor: integrationEventProcessor,
            containerOutputParser: outputParser);
    }

    [Fact]
    public async Task WhenUsageLimitIsNewlyPersisted_DeliversDispatchPausedWithCorrectResetsAt()
    {
        // Arrange
        SeedDispatchPause();
        SeedActiveRun("container-dispatch-paused-new");
        WorkerStatus exitedStatus = new(IsRunning: false, ExitCode: 1, FinishedAt: DateTimeOffset.UtcNow);
        CapturingIntegrationEventProcessor processor = new();
        DispatchAndPublishTicker sut = BuildServiceWithParser(
            UsageLimitedFutureOutput,
            exitedStatus,
            integrationEventProcessor: processor);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert — DispatchPaused delivered directly (transient SignalR-only consumer)
        DispatchPaused pausedEvent = processor.Captured
            .OfType<DispatchPaused>()
            .ShouldHaveSingleItem();
        pausedEvent.ResetsAt.ShouldBeGreaterThan(DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task WhenUsageLimitResetsAtIsInPastAndNoOpOccurs_DoesNotDeliverDispatchPaused()
    {
        // Arrange — past reset time triggers the no-op path in SetUsageLimitResetsAt
        SeedDispatchPause();
        SeedActiveRun("container-dispatch-paused-past");
        WorkerStatus exitedStatus = new(IsRunning: false, ExitCode: 1, FinishedAt: DateTimeOffset.UtcNow);
        CapturingIntegrationEventProcessor processor = new();
        DispatchAndPublishTicker sut = BuildServiceWithParser(
            UsageLimitedPastOutput,
            exitedStatus,
            integrationEventProcessor: processor);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        processor.Captured.OfType<DispatchPaused>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenNewResetTimeShorterThanExisting_DoesNotDeliverDispatchPaused()
    {
        // Arrange — existing reset is longer than the new one; extend-only semantics no-op
        DateTimeOffset longerExistingReset = DateTimeOffset.UtcNow.AddDays(6);
        SeedDispatchPause(usageLimitResetsAt: longerExistingReset);

        // Force the existing value to persist in DB (SetUsageLimitResetsAt uses UtcNow internally)
        await using (FoundryDbContext db = CreateDbContext())
        {
            DispatchPause? settings = await db.Set<DispatchPause>()
                .FirstOrDefaultAsync(TestContext.Current.CancellationToken);
            settings.ShouldNotBeNull();
            // Use EF shadow property to set the value directly, bypassing domain logic
            db.Entry(settings).Property("UsageLimitResetsAt").CurrentValue = longerExistingReset;
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        SeedActiveRun("container-dispatch-paused-shorter");
        WorkerStatus exitedStatus = new(IsRunning: false, ExitCode: 1, FinishedAt: DateTimeOffset.UtcNow);
        CapturingIntegrationEventProcessor processor = new();

        // The output has reset time of 2099 which is ~73 years — but we cap at 7 days.
        // Use a shorter future time to ensure it's less than longerExistingReset.
        DateTimeOffset shorterReset = DateTimeOffset.UtcNow.AddDays(1);
        string shorterOutput =
            $$$"""{"type":"result","terminal_reason":"blocking_limit","result":"resets at {{{shorterReset:O}}}"}""";

        DispatchAndPublishTicker sut = BuildServiceWithParser(
            shorterOutput,
            exitedStatus,
            integrationEventProcessor: processor);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        processor.Captured.OfType<DispatchPaused>().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenNoGlobalSettingsRow_DoesNotDeliverDispatchPaused()
    {
        // Arrange — deliberately NO SeedDispatchPause() call
        SeedActiveRun("container-dispatch-paused-no-settings");
        WorkerStatus exitedStatus = new(IsRunning: false, ExitCode: 1, FinishedAt: DateTimeOffset.UtcNow);
        CapturingIntegrationEventProcessor processor = new();
        DispatchAndPublishTicker sut = BuildServiceWithParser(
            UsageLimitedFutureOutput,
            exitedStatus,
            integrationEventProcessor: processor);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        processor.Captured.OfType<DispatchPaused>().ShouldBeEmpty();
    }

    private sealed class ExitedWorkerOrchestrator(WorkerStatus exitedStatus, string? logs) : IWorkerOrchestrator
    {
        public Task<Result<ContainerId>> StartAsync(WorkerContainerSpec spec, CancellationToken cancellationToken)
            => Task.FromResult(Result<ContainerId>.Fail(new Error("Test.NoDispatch", "No dispatch in usage-limit tests")));

        public Task EnsureCredentialVolumeAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task StopAndRemoveAsync(string containerId, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<WorkerStatusProbe> GetStatusAsync(string containerId, CancellationToken cancellationToken)
            => Task.FromResult<WorkerStatusProbe>(new WorkerStatusProbe.Available(exitedStatus));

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
            => Task.FromResult(logs);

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
