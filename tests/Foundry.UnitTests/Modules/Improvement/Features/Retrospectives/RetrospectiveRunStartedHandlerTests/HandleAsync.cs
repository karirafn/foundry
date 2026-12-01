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
    private async Task StartAsync(RetrospectiveRunStarted @event)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        RetrospectiveRunStartedHandler sut = new(dbContext, NullLogger<RetrospectiveRunStartedHandler>.Instance);
        await sut.HandleAsync(@event, Ct);
    }

    [Fact]
    public async Task WhenTheRunReadsASource_RecordsTheRunAndTheCommit()
    {
        // Arrange
        Audit audit = await OpenAuditAsync();
        WorkerRunId runId = WorkerRunId.New();

        // Act
        await StartAsync(new RetrospectiveRunStarted(audit.Id.Value, runId, "abc123", null, OpenedAt.AddMinutes(1)));

        // Assert
        Audit begun = await ReadAuditAsync(audit.Id);
        begun.ShouldSatisfyAllConditions(
            () => begun.WorkerRunId.ShouldBe(runId.Value),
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
            OpenedAt.AddMinutes(1)));

        // Assert
        Audit begun = await ReadAuditAsync(audit.Id);
        begun.ShouldSatisfyAllConditions(
            () => begun.Commit.ShouldBeNull(),
            () => begun.SourceUnavailableReason.ShouldBe(SourceUnavailableReasons.NoRunningCommit));
    }
}
