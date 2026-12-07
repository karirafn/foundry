using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Features.Retrospectives;
using Foundry.Modules.Workers.Contracts;
using Foundry.WebApi.Persistence;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.Retrospectives.RetrospectiveRunStartedHandlerTests;

public sealed class HandleAsync : RetrospectiveDatabase
{
    private static readonly DateTimeOffset RunStartedAt = OpenedAt.AddMinutes(9);

    private readonly RecordingAuditBroadcaster _broadcaster = new();

    private async Task StartAsync(RetrospectiveRunStarted @event)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        RetrospectiveRunStartedHandler sut = new(
            dbContext,
            _broadcaster.UpdatesFor(dbContext),
            NullLogger<RetrospectiveRunStartedHandler>.Instance);
        await sut.HandleAsync(@event, Ct);
    }

    [Fact]
    public async Task WhenTheRunReadsASource_MovesTheAuditToRunningWithTheRunTheCommitAndTheStartTime()
    {
        // Arrange
        Audit audit = await OpenAuditAsync();
        WorkerRunId runId = WorkerRunId.New();

        // Act
        await StartAsync(new RetrospectiveRunStarted(audit.Id.Value, runId, "abc123", null, RunStartedAt));

        // Assert
        Audit begun = await ReadAuditAsync(audit.Id);
        begun.ShouldSatisfyAllConditions(
            () => begun.Status.ShouldBe(AuditStatus.Running),
            () => begun.WorkerRunId.ShouldBe(runId.Value),
            () => begun.RunStartedAt.ShouldBe(RunStartedAt),
            () => begun.Commit.ShouldBe("abc123"),
            () => begun.SourceUnavailableReason.ShouldBeNull(),
            () => begun.IsRunning.ShouldBeTrue());
    }

    [Fact]
    public async Task WhenTheRunReadsThePacketOnly_RecordsWhy()
    {
        // Arrange
        Audit audit = await OpenAuditAsync();

        // Act
        await StartAsync(new RetrospectiveRunStarted(
            audit.Id.Value,
            WorkerRunId.New(),
            null,
            SourceUnavailableReasons.NoRunningCommit,
            RunStartedAt));

        // Assert
        Audit begun = await ReadAuditAsync(audit.Id);
        begun.ShouldSatisfyAllConditions(
            () => begun.Commit.ShouldBeNull(),
            () => begun.SourceUnavailableReason.ShouldBe(SourceUnavailableReasons.NoRunningCommit));
    }

    [Fact]
    public async Task WhenTheAuditStartsRunning_PushesItsRunningSnapshot()
    {
        // Arrange
        Audit audit = await OpenAuditAsync();
        WorkerRunId runId = WorkerRunId.New();

        // Act
        await StartAsync(new RetrospectiveRunStarted(audit.Id.Value, runId, "abc123", null, RunStartedAt));

        // Assert
        AuditSnapshot pushed = _broadcaster.Sent.ShouldHaveSingleItem();
        pushed.ShouldSatisfyAllConditions(
            () => pushed.Status.ShouldBe("running"),
            () => pushed.RunStartedAt.ShouldBe(RunStartedAt),
            () => pushed.WorkerRunId.ShouldBe(runId.Value));
    }

    [Fact]
    public async Task WhenTheStartIsRedelivered_KeepsTheFirstStartAndPushesNothing()
    {
        // Arrange
        Audit audit = await OpenAuditAsync();
        WorkerRunId runId = WorkerRunId.New();
        await StartAsync(new RetrospectiveRunStarted(audit.Id.Value, runId, "abc123", null, RunStartedAt));

        // Act
        await StartAsync(new RetrospectiveRunStarted(audit.Id.Value, runId, "abc123", null, RunStartedAt.AddMinutes(1)));

        // Assert
        Audit begun = await ReadAuditAsync(audit.Id);
        begun.ShouldSatisfyAllConditions(
            () => begun.RunStartedAt.ShouldBe(RunStartedAt),
            () => _broadcaster.Sent.Count.ShouldBe(1));
    }
}
