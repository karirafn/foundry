using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Shared;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerDispatchServiceTests;

public sealed class ContainerOutputCapture : WorkerDispatchServiceTestBase
{
    [Fact]
    public async Task WhenContainerExitsWithNonZero_ContainerOutputStoredOnFailedRun()
    {
        // Arrange
        SeedActiveRun("container-nonzero-output");
        WorkerStatus failedStatus = new(IsRunning: false, ExitCode: 1, FinishedAt: DateTimeOffset.UtcNow);
        LogCapturingStub orchestrator = new(status: failedStatus, logs: "error: something went wrong");
        DispatchAndPublishTicker sut = BuildService(orchestrator);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext assertDb = CreateDbContext();
        WorkerRun? run = await assertDb.Set<WorkerRun>().SingleOrDefaultAsync(TestContext.Current.CancellationToken);
        FailedRun failedRun = run.ShouldBeOfType<FailedRun>();
        failedRun.ContainerOutput.ShouldBe("error: something went wrong");
    }

    [Fact]
    public async Task WhenContainerNotFound_ContainerOutputIsNull()
    {
        // Arrange — seed ActiveRun; first tick: reconciliation sees null status → FailedRun
        SeedActiveRun("container-not-found-output");
        LogCapturingStub orchestrator = new(status: null, logs: "should-not-be-captured");
        DispatchAndPublishTicker sut = BuildService(orchestrator);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext assertDb = CreateDbContext();
        WorkerRun? run = await assertDb.Set<WorkerRun>().SingleOrDefaultAsync(TestContext.Current.CancellationToken);
        FailedRun failedRun = run.ShouldBeOfType<FailedRun>();
        failedRun.ContainerOutput.ShouldBeNull();
    }

    [Fact]
    public async Task WhenGetLogsAsyncThrows_ContainerOutputIsNullAndTransitionSucceeds()
    {
        // Arrange
        SeedActiveRun("container-logs-throw");
        WorkerStatus failedStatus = new(IsRunning: false, ExitCode: 1, FinishedAt: DateTimeOffset.UtcNow);
        LogCapturingStub orchestrator = new(status: failedStatus, logs: null, getLogsThrows: true);
        DispatchAndPublishTicker sut = BuildService(orchestrator);

        // Act — must not throw even though GetLogsAsync throws
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert — transition still succeeded; ContainerOutput is null
        await using FoundryDbContext assertDb = CreateDbContext();
        WorkerRun? run = await assertDb.Set<WorkerRun>().SingleOrDefaultAsync(TestContext.Current.CancellationToken);
        FailedRun failedRun = run.ShouldBeOfType<FailedRun>();
        failedRun.ContainerOutput.ShouldBeNull();
    }

    [Fact]
    public async Task WhenOrphanedRunReconciled_ContainerOutputIsNull()
    {
        // Arrange — first tick: reconciliation finds container not found → fails as orphaned
        SeedActiveRun("orphaned-container-output");
        LogCapturingStub orchestrator = new(status: null, logs: "should-not-be-captured");
        DispatchAndPublishTicker sut = BuildService(orchestrator);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext assertDb = CreateDbContext();
        WorkerRun? run = await assertDb.Set<WorkerRun>().SingleOrDefaultAsync(TestContext.Current.CancellationToken);
        FailedRun failedRun = run.ShouldBeOfType<FailedRun>();
        failedRun.ContainerOutput.ShouldBeNull();
    }

    [Fact]
    public async Task WhenContainerOutputExceedsMaxLength_OutputIsTruncatedBeforeStore()
    {
        // Arrange
        SeedActiveRun("container-output-overflow");
        WorkerStatus failedStatus = new(IsRunning: false, ExitCode: 1, FinishedAt: DateTimeOffset.UtcNow);
        string oversizedOutput = new('x', 65537);
        LogCapturingStub orchestrator = new(status: failedStatus, logs: oversizedOutput);
        DispatchAndPublishTicker sut = BuildService(orchestrator);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext assertDb = CreateDbContext();
        WorkerRun? run = await assertDb.Set<WorkerRun>().SingleOrDefaultAsync(TestContext.Current.CancellationToken);
        FailedRun failedRun = run.ShouldBeOfType<FailedRun>();
        failedRun.ContainerOutput.ShouldNotBeNull();
        failedRun.ContainerOutput!.Length.ShouldBeLessThanOrEqualTo(65536);
    }

    [Fact]
    public async Task WhenContainerOutputExceedsMaxLength_TailIsKept()
    {
        // Arrange — stream-json output ends with the result event, so truncation must keep the tail
        SeedActiveRun("container-output-tail");
        WorkerStatus failedStatus = new(IsRunning: false, ExitCode: 1, FinishedAt: DateTimeOffset.UtcNow);
        const string tail = """{"type":"result","subtype":"success","is_error":false,"result":"TAIL"}""";
        string oversizedOutput = "HEAD" + new string('x', 70_000) + "\n" + tail;
        LogCapturingStub orchestrator = new(status: failedStatus, logs: oversizedOutput);
        DispatchAndPublishTicker sut = BuildService(orchestrator);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert
        await using FoundryDbContext assertDb = CreateDbContext();
        WorkerRun? run = await assertDb.Set<WorkerRun>().SingleOrDefaultAsync(TestContext.Current.CancellationToken);
        FailedRun failedRun = run.ShouldBeOfType<FailedRun>();
        failedRun.ShouldSatisfyAllConditions(
            () => failedRun.ContainerOutput.ShouldNotBeNull().ShouldEndWith(tail),
            () => failedRun.ContainerOutput!.ShouldNotStartWith("HEAD"),
            () => failedRun.ContainerOutput!.Length.ShouldBeLessThanOrEqualTo(65_536));
    }

    private async Task<string> CaptureOutputAsync(string log)
    {
        SeedActiveRun("container-output-capture");
        WorkerStatus failedStatus = new(IsRunning: false, ExitCode: 1, FinishedAt: DateTimeOffset.UtcNow);
        DispatchAndPublishTicker sut = BuildService(new LogCapturingStub(status: failedStatus, logs: log));

        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        await using FoundryDbContext assertDb = CreateDbContext();
        WorkerRun? run = await assertDb.Set<WorkerRun>().SingleOrDefaultAsync(TestContext.Current.CancellationToken);

        return run.ShouldBeOfType<FailedRun>().ContainerOutput.ShouldNotBeNull();
    }

    private static string ResultEvent(string marker, string prefix = "") =>
        prefix + $$$"""{"type":"result","subtype":"success","is_error":false,"result":"{{{marker}}}","structured_output":{"outcome":"done"}}""" + "\n";

    private static string Filler(int lines) => string.Concat(Enumerable.Repeat(new string('x', 99) + "\n", lines));

    [Fact]
    public async Task WhenTheLogFitsTheCapturedLength_ItIsStoredUnchanged()
    {
        // Arrange
        string log = ResultEvent("EARLY") + Filler(600);

        // Act
        string output = await CaptureOutputAsync(log);

        // Assert
        output.ShouldBe(log);
    }

    [Fact]
    public async Task WhenALongLogHoldsAResultEventBeforeTheTail_ItIsKeptInLogOrderAheadOfTheTailOnce()
    {
        // Arrange
        string timestamp = "2026-06-29T21:24:05.123456789Z ";
        string early = ResultEvent("EARLY", timestamp);
        string newest = ResultEvent("LATE", timestamp);
        string log = early + Filler(300) + newest + Filler(700) + ResultEvent("LAST");

        // Act
        string output = await CaptureOutputAsync(log);

        // Assert
        output.ShouldSatisfyAllConditions(
            () => output.ShouldStartWith(early + newest),
            () => output.ShouldEndWith(log[^30_000..]),
            () => output.Length.ShouldBeLessThanOrEqualTo(65_536),
            () => output.Split("\"EARLY\"").Length.ShouldBe(2),
            () => output.Split("\"LAST\"").Length.ShouldBe(2));
    }

    [Fact]
    public async Task WhenKeptResultEventsExceedTheirBudget_TheNewestAreKeptAndTheEventThatDoesNotFitEndsTheSelection()
    {
        // Arrange — each big event is about 10,000 characters, so three fit the 32,768 budget and the fourth does not;
        // the small older event would still fit, but the selection has already ended.
        static string Big(string marker) => ResultEvent(marker).Replace("\"result\":\"" + marker + "\"", "\"result\":\"" + marker + new string('y', 10_000) + "\"", StringComparison.Ordinal);
        string kept = Big("E2") + Big("E3") + Big("E4");
        string log = ResultEvent("E0") + Big("E1") + kept + Filler(700);

        // Act
        string output = await CaptureOutputAsync(log);

        // Assert
        string tail = output[kept.Length..];
        output.ShouldSatisfyAllConditions(
            () => output.ShouldStartWith(kept),
            () => log.ShouldEndWith(tail),
            () => log[log.Length - tail.Length - 1].ShouldBe('\n'),
            () => output.ShouldNotContain("\"E0"),
            () => output.ShouldNotContain("\"E1"),
            () => output.ShouldContain("\"E2"),
            () => output.ShouldContain("\"E3"),
            () => output.ShouldContain("\"E4"),
            () => output.Length.ShouldBeLessThanOrEqualTo(65_536));
    }

    [Fact]
    public async Task WhenContainerExitsWithNonZero_GetLogsAsyncCalledBeforeStop()
    {
        // Arrange
        SeedActiveRun("container-log-order");
        WorkerStatus failedStatus = new(IsRunning: false, ExitCode: 1, FinishedAt: DateTimeOffset.UtcNow);
        LogCapturingStub orchestrator = new(status: failedStatus, logs: "exit output");
        DispatchAndPublishTicker sut = BuildService(orchestrator);

        // Act
        await sut.ExecuteTickAsync(TestContext.Current.CancellationToken);

        // Assert — logs captured before container stopped
        orchestrator.GetLogsCallCount.ShouldBeGreaterThan(0);
        orchestrator.GetLogsCalledBeforeStop.ShouldBeTrue();
    }

    private sealed class LogCapturingStub : IWorkerOrchestrator
    {
        private readonly WorkerStatus? _status;
        private readonly string? _logs;
        private readonly bool _getLogsThrows;
        private bool _stopCalled;

        public int GetLogsCallCount { get; private set; }
        public bool GetLogsCalledBeforeStop { get; private set; }

        public LogCapturingStub(WorkerStatus? status, string? logs, bool getLogsThrows = false)
        {
            _status = status;
            _logs = logs;
            _getLogsThrows = getLogsThrows;
        }

        public Task<Result<ContainerId>> StartAsync(WorkerContainerSpec spec, CancellationToken cancellationToken)
            => Task.FromResult(Result<ContainerId>.Fail(new Error("Test.NoDispatch", "No dispatch in log capture tests")));

        public Task EnsureCredentialVolumeAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task StopAndRemoveAsync(string containerId, CancellationToken cancellationToken)
        {
            _stopCalled = true;
            return Task.CompletedTask;
        }

        public Task<WorkerStatusProbe> GetStatusAsync(string containerId, CancellationToken cancellationToken)
            => Task.FromResult<WorkerStatusProbe>(_status is null
                ? new WorkerStatusProbe.NotFound()
                : new WorkerStatusProbe.Available(_status));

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
        {
            GetLogsCallCount++;
            GetLogsCalledBeforeStop = !_stopCalled;

            if (_getLogsThrows)
            {
                throw new InvalidOperationException("GetLogs failed");
            }

            return Task.FromResult(_logs);
        }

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
