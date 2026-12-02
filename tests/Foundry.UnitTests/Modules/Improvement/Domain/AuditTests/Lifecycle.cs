using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Packet;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.AuditTests;

public sealed class Lifecycle
{
    private static readonly DateTimeOffset OpenedAt = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset EndedAt = OpenedAt.AddHours(1);
    private static readonly AuditCounts Counts = new(New: 2, Resighted: 1, Withdrawn: 1, Reverts: 1, Dropped: 3);

    internal static Audit Open() =>
        Audit.Open(
            AuditId.New(),
            MetricsPacketId.New(),
            new AuditInput("{}", "[]", null, [], [], null, SourceUnavailableReasons.RepositoryUnset),
            OpenedAt);

    [Fact]
    public void WhenOpened_IsRunningWithNoRunNoResultAndNoCounts()
    {
        // Act
        Audit audit = Open();

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => audit.IsRunning.ShouldBeTrue(),
            () => audit.StartedAt.ShouldBe(OpenedAt),
            () => audit.WorkerRunId.ShouldBeNull(),
            () => audit.EndedAt.ShouldBeNull(),
            () => audit.Result.ShouldBeNull(),
            () => audit.Counts.ShouldBeNull());
    }

    [Fact]
    public void WhenBegun_RecordsTheRunAndItsSource()
    {
        // Arrange
        Audit audit = Open();
        Guid runId = Guid.NewGuid();

        // Act
        bool begun = audit.Begin(runId, "abc123", null);

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => begun.ShouldBeTrue(),
            () => audit.WorkerRunId.ShouldBe(runId),
            () => audit.Commit.ShouldBe("abc123"),
            () => audit.SourceUnavailableReason.ShouldBeNull(),
            () => audit.IsRunning.ShouldBeTrue());
    }

    [Fact]
    public void WhenBegunWithoutASource_RecordsWhy()
    {
        // Arrange
        Audit audit = Open();

        // Act
        audit.Begin(Guid.NewGuid(), null, SourceUnavailableReasons.CommitNotOnRemote);

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => audit.Commit.ShouldBeNull(),
            () => audit.SourceUnavailableReason.ShouldBe(SourceUnavailableReasons.CommitNotOnRemote));
    }

    [Fact]
    public void WhenCompleted_EndsWithTheResultCompletedAndTheCounts()
    {
        // Arrange
        Audit audit = Open();
        Guid runId = Guid.NewGuid();
        audit.Begin(runId, "abc123", null);

        // Act
        bool completed = audit.Complete(runId, "abc123", Counts, EndedAt);

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => completed.ShouldBeTrue(),
            () => audit.IsRunning.ShouldBeFalse(),
            () => audit.EndedAt.ShouldBe(EndedAt),
            () => audit.Result.ShouldBe(AuditResult.Completed),
            () => audit.Counts.ShouldBe(Counts),
            () => audit.Commit.ShouldBe("abc123"),
            () => audit.FailureCategory.ShouldBeNull());
    }

    [Fact]
    public void WhenCompletedBeforeTheStartWasRecorded_RecordsTheRun()
    {
        // Arrange
        Audit audit = Open();
        Guid runId = Guid.NewGuid();

        // Act
        audit.Complete(runId, null, Counts, EndedAt);

        // Assert
        audit.WorkerRunId.ShouldBe(runId);
    }

    [Fact]
    public void WhenFailed_EndsWithTheResultFailedAndTheCategory()
    {
        // Arrange
        Audit audit = Open();

        // Act
        bool failed = audit.Fail(Guid.NewGuid(), "timed_out", EndedAt);

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => failed.ShouldBeTrue(),
            () => audit.IsRunning.ShouldBeFalse(),
            () => audit.EndedAt.ShouldBe(EndedAt),
            () => audit.Result.ShouldBe(AuditResult.Failed),
            () => audit.FailureCategory.ShouldBe("timed_out"),
            () => audit.Counts.ShouldBeNull());
    }

    [Fact]
    public void WhenEnded_IgnoresAnyLaterBeginCompleteOrFail()
    {
        // Arrange
        Audit audit = Open();
        audit.Fail(Guid.NewGuid(), "timed_out", EndedAt);

        // Act
        bool begun = audit.Begin(Guid.NewGuid(), "def456", null);
        bool completed = audit.Complete(Guid.NewGuid(), "def456", Counts, EndedAt.AddHours(1));
        bool failed = audit.Fail(Guid.NewGuid(), "non_zero_exit", EndedAt.AddHours(1));

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => begun.ShouldBeFalse(),
            () => completed.ShouldBeFalse(),
            () => failed.ShouldBeFalse(),
            () => audit.Result.ShouldBe(AuditResult.Failed),
            () => audit.FailureCategory.ShouldBe("timed_out"),
            () => audit.EndedAt.ShouldBe(EndedAt),
            () => audit.Commit.ShouldBeNull());
    }
}
