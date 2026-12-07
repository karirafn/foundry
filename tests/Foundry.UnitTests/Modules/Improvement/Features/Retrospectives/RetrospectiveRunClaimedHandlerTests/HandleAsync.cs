using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Features.Retrospectives;
using Foundry.Modules.Workers.Contracts;
using Foundry.WebApi.Persistence;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.Retrospectives.RetrospectiveRunClaimedHandlerTests;

public sealed class HandleAsync : RetrospectiveDatabase
{
    private static readonly DateTimeOffset ClaimedAt = OpenedAt.AddMinutes(8);

    private readonly RecordingAuditBroadcaster _broadcaster = new();

    private async Task ClaimAsync(RetrospectiveRunClaimed @event)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        RetrospectiveRunClaimedHandler sut = new(
            dbContext,
            _broadcaster.UpdatesFor(dbContext),
            NullLogger<RetrospectiveRunClaimedHandler>.Instance);
        await sut.HandleAsync(@event, Ct);
    }

    private async Task StartAsync(Audit audit, WorkerRunId runId)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        RetrospectiveRunStartedHandler sut = new(
            dbContext,
            new RecordingAuditBroadcaster().UpdatesFor(dbContext),
            NullLogger<RetrospectiveRunStartedHandler>.Instance);
        await sut.HandleAsync(new RetrospectiveRunStarted(audit.Id.Value, runId, "abc123", null, ClaimedAt.AddMinutes(1)), Ct);
    }

    [Fact]
    public async Task WhenTheAuditIsRequested_MovesItToClaimedWithTheRunAndTheClaimTime()
    {
        // Arrange
        Audit audit = await OpenAuditAsync();
        WorkerRunId runId = WorkerRunId.New();

        // Act
        await ClaimAsync(new RetrospectiveRunClaimed(audit.Id.Value, runId, ClaimedAt));

        // Assert
        Audit claimed = await ReadAuditAsync(audit.Id);
        claimed.ShouldSatisfyAllConditions(
            () => claimed.Status.ShouldBe(AuditStatus.Claimed),
            () => claimed.WorkerRunId.ShouldBe(runId.Value),
            () => claimed.ClaimedAt.ShouldBe(ClaimedAt),
            () => claimed.IsRunning.ShouldBeTrue());
    }

    [Fact]
    public async Task WhenTheAuditIsClaimed_PushesItsClaimedSnapshot()
    {
        // Arrange
        Audit audit = await OpenAuditAsync();
        WorkerRunId runId = WorkerRunId.New();

        // Act
        await ClaimAsync(new RetrospectiveRunClaimed(audit.Id.Value, runId, ClaimedAt));

        // Assert
        AuditSnapshot pushed = _broadcaster.Sent.ShouldHaveSingleItem();
        pushed.ShouldSatisfyAllConditions(
            () => pushed.Status.ShouldBe("claimed"),
            () => pushed.Result.ShouldBe("running"),
            () => pushed.ClaimedAt.ShouldBe(ClaimedAt),
            () => pushed.WorkerRunId.ShouldBe(runId.Value));
    }

    [Fact]
    public async Task WhenTheClaimIsRedelivered_KeepsTheFirstClaimAndPushesOnce()
    {
        // Arrange
        Audit audit = await OpenAuditAsync();
        WorkerRunId runId = WorkerRunId.New();
        await ClaimAsync(new RetrospectiveRunClaimed(audit.Id.Value, runId, ClaimedAt));

        // Act
        await ClaimAsync(new RetrospectiveRunClaimed(audit.Id.Value, runId, ClaimedAt.AddMinutes(1)));

        // Assert
        Audit claimed = await ReadAuditAsync(audit.Id);
        claimed.ShouldSatisfyAllConditions(
            () => claimed.ClaimedAt.ShouldBe(ClaimedAt),
            () => _broadcaster.Sent.Count.ShouldBe(1));
    }

    [Fact]
    public async Task WhenTheClaimArrivesAfterTheRunStarted_LeavesTheAuditRunningAndPushesNothing()
    {
        // Arrange
        Audit audit = await OpenAuditAsync();
        WorkerRunId runId = WorkerRunId.New();
        await StartAsync(audit, runId);

        // Act
        await ClaimAsync(new RetrospectiveRunClaimed(audit.Id.Value, runId, ClaimedAt));

        // Assert
        Audit running = await ReadAuditAsync(audit.Id);
        running.ShouldSatisfyAllConditions(
            () => running.Status.ShouldBe(AuditStatus.Running),
            () => running.ClaimedAt.ShouldBeNull(),
            () => _broadcaster.Sent.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenTheAuditDoesNotExist_ChangesNothingAndPushesNothing()
    {
        // Arrange
        Audit stored = await OpenAuditAsync();

        // Act
        await ClaimAsync(new RetrospectiveRunClaimed(Guid.NewGuid(), WorkerRunId.New(), ClaimedAt));

        // Assert
        Audit unchanged = await ReadAuditAsync(stored.Id);
        unchanged.ShouldSatisfyAllConditions(
            () => unchanged.Status.ShouldBe(AuditStatus.Requested),
            () => _broadcaster.Sent.ShouldBeEmpty());
    }
}
