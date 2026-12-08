using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Features.Retrospectives;
using Foundry.Modules.Workers.Contracts;
using Foundry.WebApi.Persistence;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.Retrospectives.RetrospectiveRunFailedHandlerTests;

public sealed class HandleAsync : RetrospectiveDatabase
{
    private static readonly DateTimeOffset FailedAt = OpenedAt.AddHours(1);

    private readonly RecordingAuditBroadcaster _broadcaster = new();

    private async Task FailAsync(RetrospectiveRunFailed @event)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        RetrospectiveRunFailedHandler sut = new(
            dbContext,
            _broadcaster.UpdatesFor(dbContext),
            NullLogger<RetrospectiveRunFailedHandler>.Instance);
        await sut.HandleAsync(@event, Ct);
    }

    private static RetrospectiveRunFailed Failed(Audit audit, string category = "timed_out", DateTimeOffset? at = null) =>
        new(audit.Id.Value, WorkerRunId.New(), category, "The run timed out.", at ?? FailedAt);

    [Fact]
    public async Task WhenTheAuditIsRunning_EndsItAsFailedWithTheCategory()
    {
        // Arrange
        Audit audit = await OpenAuditAsync();
        RetrospectiveRunFailed @event = Failed(audit);

        // Act
        await FailAsync(@event);

        // Assert
        Audit failed = await ReadAuditAsync(audit.Id);
        failed.ShouldSatisfyAllConditions(
            () => failed.IsRunning.ShouldBeFalse(),
            () => failed.EndedAt.ShouldBe(FailedAt),
            () => failed.Status.ShouldBe(AuditStatus.Failed),
            () => failed.FailureCategory.ShouldBe("timed_out"),
            () => failed.WorkerRunId.ShouldBe(@event.WorkerRunId.Value),
            () => failed.FailedDuring.ShouldBe(AuditStatus.Requested),
            () => failed.Counts.ShouldBeNull());
    }

    [Fact]
    public async Task WhenTheAuditFails_PushesItsFailedSnapshot()
    {
        // Arrange
        Audit audit = await OpenAuditAsync();

        // Act
        await FailAsync(Failed(audit));

        // Assert
        AuditSnapshot pushed = _broadcaster.Sent.ShouldHaveSingleItem();
        pushed.ShouldSatisfyAllConditions(
            () => pushed.Status.ShouldBe("failed"),
            () => pushed.Result.ShouldBe("failed"),
            () => pushed.EndedAt.ShouldBe(FailedAt),
            () => pushed.FailureCategory.ShouldBe("timed_out"),
            () => pushed.FailedDuring.ShouldBe("requested"));
    }

    [Fact]
    public async Task WhenTheFailureIsRedelivered_KeepsTheFirstEndAndPushesOnce()
    {
        // Arrange
        Audit audit = await OpenAuditAsync();
        await FailAsync(Failed(audit));

        // Act
        await FailAsync(Failed(audit, "non_zero_exit", FailedAt.AddHours(1)));

        // Assert
        Audit failed = await ReadAuditAsync(audit.Id);
        failed.ShouldSatisfyAllConditions(
            () => failed.EndedAt.ShouldBe(FailedAt),
            () => failed.FailureCategory.ShouldBe("timed_out"),
            () => _broadcaster.Sent.Count.ShouldBe(1));
    }

    [Fact]
    public async Task WhenTheAuditDoesNotExist_DoesNothing()
    {
        // Arrange
        Audit stored = await OpenAuditAsync();
        Audit notStored = Audit.Open(AuditId.New(), stored.PacketId, stored.Input, OpenedAt);

        // Act
        await FailAsync(Failed(notStored));

        // Assert
        (await ReadAuditAsync(stored.Id)).IsRunning.ShouldBeTrue();
    }
}
