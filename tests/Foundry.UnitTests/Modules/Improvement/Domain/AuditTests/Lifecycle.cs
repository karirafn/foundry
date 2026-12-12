using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Packet;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.AuditTests;

public sealed class Lifecycle
{
    private static readonly DateTimeOffset OpenedAt = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ClaimedAt = OpenedAt.AddMinutes(8);
    private static readonly DateTimeOffset RunStartedAt = ClaimedAt.AddMinutes(1);
    private static readonly DateTimeOffset EndedAt = OpenedAt.AddHours(1);
    private static readonly AuditCounts Counts = new(New: 2, Resighted: 1, Withdrawn: 1, Reverts: 1, Dropped: 3);
    private static readonly Guid RunId = Guid.NewGuid();
    private const string Summary = "Runs time out on large repositories.";
    private const string Reason = "The run timed out after 30 minutes.";
    private static readonly IReadOnlyList<AuditFriction> Friction = [new AuditFriction("environment", "Slow clone")];

    internal static Audit Open() =>
        Audit.Open(
            AuditId.New(),
            MetricsPacketId.New(),
            new AuditInput("{}", "[]", null, null, [], [], null, SourceUnavailableReasons.RepositoryUnset),
            OpenedAt);

    private static Audit Claimed()
    {
        Audit audit = Open();
        audit.Claim(RunId, ClaimedAt);
        return audit;
    }

    private static Audit Running()
    {
        Audit audit = Claimed();
        audit.Begin(RunId, "abc123", null, RunStartedAt);
        return audit;
    }

    private static Audit Completed()
    {
        Audit audit = Running();
        audit.Complete(RunId, "abc123", Summary, Friction, Counts, EndedAt);
        return audit;
    }

    private static Audit Failed()
    {
        Audit audit = Running();
        audit.Fail(RunId, "timed_out", Reason, EndedAt);
        return audit;
    }

    [Fact]
    public void WhenOpened_IsRequestedAndRunningWithNoRunAndNoCounts()
    {
        // Act
        Audit audit = Open();

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => audit.Status.ShouldBe(AuditStatus.Requested),
            () => audit.IsRunning.ShouldBeTrue(),
            () => audit.StartedAt.ShouldBe(OpenedAt),
            () => audit.WorkerRunId.ShouldBeNull(),
            () => audit.ClaimedAt.ShouldBeNull(),
            () => audit.RunStartedAt.ShouldBeNull(),
            () => audit.EndedAt.ShouldBeNull(),
            () => audit.Counts.ShouldBeNull(),
            () => audit.Summary.ShouldBeNull(),
            () => audit.Friction.ShouldBeEmpty(),
            () => audit.FailedDuring.ShouldBeNull(),
            () => audit.FailureReason.ShouldBeNull());
    }

    [Fact]
    public void WhenClaimed_RecordsTheRunAndWhenItWasClaimed()
    {
        // Arrange
        Audit audit = Open();

        // Act
        bool claimed = audit.Claim(RunId, ClaimedAt);

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => claimed.ShouldBeTrue(),
            () => audit.Status.ShouldBe(AuditStatus.Claimed),
            () => audit.WorkerRunId.ShouldBe(RunId),
            () => audit.ClaimedAt.ShouldBe(ClaimedAt),
            () => audit.IsRunning.ShouldBeTrue());
    }

    [Fact]
    public void WhenClaimedTwice_KeepsTheFirstClaim()
    {
        // Arrange
        Audit audit = Claimed();

        // Act
        bool claimed = audit.Claim(Guid.NewGuid(), ClaimedAt.AddMinutes(5));

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => claimed.ShouldBeFalse(),
            () => audit.WorkerRunId.ShouldBe(RunId),
            () => audit.ClaimedAt.ShouldBe(ClaimedAt));
    }

    [Fact]
    public void WhenTheClaimArrivesAfterTheRunStarted_ChangesNothing()
    {
        // Arrange
        Audit audit = Open();
        audit.Begin(RunId, "abc123", null, RunStartedAt);

        // Act
        bool claimed = audit.Claim(RunId, ClaimedAt);

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => claimed.ShouldBeFalse(),
            () => audit.Status.ShouldBe(AuditStatus.Running),
            () => audit.ClaimedAt.ShouldBeNull());
    }

    [Fact]
    public void WhenBegun_RecordsTheRunItsSourceAndWhenItStarted()
    {
        // Arrange
        Audit audit = Claimed();

        // Act
        bool begun = audit.Begin(RunId, "abc123", null, RunStartedAt);

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => begun.ShouldBeTrue(),
            () => audit.Status.ShouldBe(AuditStatus.Running),
            () => audit.WorkerRunId.ShouldBe(RunId),
            () => audit.RunStartedAt.ShouldBe(RunStartedAt),
            () => audit.Commit.ShouldBe("abc123"),
            () => audit.SourceUnavailableReason.ShouldBeNull(),
            () => audit.IsRunning.ShouldBeTrue());
    }

    [Fact]
    public void WhenBegunWithoutAClaim_MovesFromRequestedToRunning()
    {
        // Arrange
        Audit audit = Open();

        // Act
        bool begun = audit.Begin(RunId, "abc123", null, RunStartedAt);

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => begun.ShouldBeTrue(),
            () => audit.Status.ShouldBe(AuditStatus.Running),
            () => audit.WorkerRunId.ShouldBe(RunId));
    }

    [Fact]
    public void WhenBegunWithoutASource_RecordsWhy()
    {
        // Arrange
        Audit audit = Claimed();

        // Act
        audit.Begin(RunId, null, SourceUnavailableReasons.CommitNotOnRemote, RunStartedAt);

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => audit.Commit.ShouldBeNull(),
            () => audit.SourceUnavailableReason.ShouldBe(SourceUnavailableReasons.CommitNotOnRemote));
    }

    [Fact]
    public void WhenBegunTwice_KeepsTheFirstStart()
    {
        // Arrange
        Audit audit = Running();

        // Act
        bool begun = audit.Begin(RunId, "def456", null, RunStartedAt.AddMinutes(5));

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => begun.ShouldBeFalse(),
            () => audit.RunStartedAt.ShouldBe(RunStartedAt),
            () => audit.Commit.ShouldBe("abc123"));
    }

    [Fact]
    public void WhenCompleted_EndsAsCompletedWithTheCounts()
    {
        // Arrange
        Audit audit = Running();

        // Act
        bool completed = audit.Complete(RunId, "abc123", Summary, Friction, Counts, EndedAt);

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => completed.ShouldBeTrue(),
            () => audit.Status.ShouldBe(AuditStatus.Completed),
            () => audit.IsRunning.ShouldBeFalse(),
            () => audit.EndedAt.ShouldBe(EndedAt),
            () => audit.Counts.ShouldBe(Counts),
            () => audit.Commit.ShouldBe("abc123"),
            () => audit.FailureCategory.ShouldBeNull(),
            () => audit.FailedDuring.ShouldBeNull());
    }

    [Fact]
    public void WhenCompleted_StoresTheVerdictsSummaryAndFriction()
    {
        // Arrange
        Audit audit = Running();

        // Act
        audit.Complete(RunId, "abc123", Summary, Friction, Counts, EndedAt);

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => audit.Summary.ShouldBe(Summary),
            () => audit.Friction.ShouldBe([new AuditFriction("environment", "Slow clone")]));
    }

    [Fact]
    public void WhenCompletedWithNoFriction_StoresAnEmptyList()
    {
        // Arrange
        Audit audit = Running();

        // Act
        audit.Complete(RunId, "abc123", Summary, [], Counts, EndedAt);

        // Assert
        audit.Friction.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void WhenCompletedWithABlankSummary_Throws(string summary)
    {
        // Arrange
        Audit audit = Running();

        // Act & Assert
        Should.Throw<ArgumentException>(() => audit.Complete(RunId, "abc123", summary, Friction, Counts, EndedAt));
        audit.Status.ShouldBe(AuditStatus.Running);
    }

    [Fact]
    public void WhenCompletedWithASummaryLongerThanTheLimit_Throws()
    {
        // Arrange
        Audit audit = Running();
        string summary = new('a', Audit.SummaryMaxLength + 1);

        // Act & Assert
        Should.Throw<ArgumentException>(() => audit.Complete(RunId, "abc123", summary, Friction, Counts, EndedAt));
        audit.Status.ShouldBe(AuditStatus.Running);
    }

    [Fact]
    public void WhenCompletedWithASummaryAtTheLimit_StoresIt()
    {
        // Arrange
        Audit audit = Running();
        string summary = new('a', Audit.SummaryMaxLength);

        // Act
        audit.Complete(RunId, "abc123", summary, Friction, Counts, EndedAt);

        // Assert
        audit.Summary.ShouldBe(summary);
    }

    [Fact]
    public void WhenCompletedWithNoFrictionList_Throws()
    {
        // Arrange
        Audit audit = Running();

        // Act & Assert
        Should.Throw<ArgumentNullException>(() => audit.Complete(RunId, "abc123", Summary, null!, Counts, EndedAt));
    }

    [Theory]
    [InlineData("requested")]
    [InlineData("claimed")]
    [InlineData("running")]
    public void WhenFailed_RecordsTheStatusItFailedDuring(string token)
    {
        // Arrange
        AuditStatus status = AuditStatusTokens.Table.FromToken(token)!.Value;
        Audit audit = status switch
        {
            AuditStatus.Requested => Open(),
            AuditStatus.Claimed => Claimed(),
            _ => Running(),
        };

        // Act
        audit.Fail(RunId, "timed_out", null, EndedAt);

        // Assert
        audit.FailedDuring.ShouldBe(status);
    }

    [Fact]
    public void WhenCompletedBeforeTheStartWasRecorded_RecordsTheRun()
    {
        // Arrange
        Audit audit = Open();

        // Act
        bool completed = audit.Complete(RunId, null, Summary, Friction, Counts, EndedAt);

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => completed.ShouldBeTrue(),
            () => audit.Status.ShouldBe(AuditStatus.Completed),
            () => audit.WorkerRunId.ShouldBe(RunId));
    }

    [Fact]
    public void WhenFailedWhileRunning_EndsAsFailedWithTheCategory()
    {
        // Arrange
        Audit audit = Running();

        // Act
        bool failed = audit.Fail(RunId, "timed_out", null, EndedAt);

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => failed.ShouldBeTrue(),
            () => audit.Status.ShouldBe(AuditStatus.Failed),
            () => audit.IsRunning.ShouldBeFalse(),
            () => audit.EndedAt.ShouldBe(EndedAt),
            () => audit.FailureCategory.ShouldBe("timed_out"),
            () => audit.Counts.ShouldBeNull());
    }

    [Fact]
    public void WhenFailedWhileClaimed_EndsAsFailed()
    {
        // Arrange
        Audit audit = Claimed();

        // Act
        bool failed = audit.Fail(RunId, "prepare_failed", null, EndedAt);

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => failed.ShouldBeTrue(),
            () => audit.Status.ShouldBe(AuditStatus.Failed),
            () => audit.EndedAt.ShouldBe(EndedAt));
    }

    [Fact]
    public void WhenFailedWhileRequested_EndsAsFailedAndRecordsTheRun()
    {
        // Arrange
        Audit audit = Open();

        // Act
        bool failed = audit.Fail(RunId, "timed_out", null, EndedAt);

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => failed.ShouldBeTrue(),
            () => audit.Status.ShouldBe(AuditStatus.Failed),
            () => audit.WorkerRunId.ShouldBe(RunId));
    }

    [Fact]
    public void WhenFailed_IgnoresAnyLaterClaimBeginCompleteOrFail()
    {
        // Arrange
        Audit audit = Failed();

        // Act
        bool claimed = audit.Claim(Guid.NewGuid(), EndedAt.AddHours(1));
        bool begun = audit.Begin(Guid.NewGuid(), "def456", null, EndedAt.AddHours(1));
        bool completed = audit.Complete(Guid.NewGuid(), "def456", "Another summary.", [], Counts, EndedAt.AddHours(1));
        bool failed = audit.Fail(Guid.NewGuid(), "non_zero_exit", null, EndedAt.AddHours(1));

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => claimed.ShouldBeFalse(),
            () => begun.ShouldBeFalse(),
            () => completed.ShouldBeFalse(),
            () => failed.ShouldBeFalse(),
            () => audit.Status.ShouldBe(AuditStatus.Failed),
            () => audit.FailedDuring.ShouldBe(AuditStatus.Running),
            () => audit.FailureCategory.ShouldBe("timed_out"),
            () => audit.EndedAt.ShouldBe(EndedAt),
            () => audit.Commit.ShouldBe("abc123"),
            () => audit.ClaimedAt.ShouldBe(ClaimedAt),
            () => audit.RunStartedAt.ShouldBe(RunStartedAt));
    }

    [Fact]
    public void WhenCompleted_IgnoresAnyLaterClaimBeginCompleteOrFail()
    {
        // Arrange
        Audit audit = Completed();

        // Act
        bool claimed = audit.Claim(Guid.NewGuid(), EndedAt.AddHours(1));
        bool begun = audit.Begin(Guid.NewGuid(), "def456", null, EndedAt.AddHours(1));
        bool completed = audit.Complete(Guid.NewGuid(), "def456", "Another summary.", [], Counts with { New = 9 }, EndedAt.AddHours(1));
        bool failed = audit.Fail(Guid.NewGuid(), "non_zero_exit", null, EndedAt.AddHours(1));

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => claimed.ShouldBeFalse(),
            () => begun.ShouldBeFalse(),
            () => completed.ShouldBeFalse(),
            () => failed.ShouldBeFalse(),
            () => audit.Status.ShouldBe(AuditStatus.Completed),
            () => audit.Counts.ShouldBe(Counts),
            () => audit.Summary.ShouldBe(Summary),
            () => audit.Friction.ShouldBe(Friction),
            () => audit.FailureCategory.ShouldBeNull(),
            () => audit.FailedDuring.ShouldBeNull(),
            () => audit.EndedAt.ShouldBe(EndedAt));
    }

    [Fact]
    public void WhenFailedWithAReason_KeepsIt()
    {
        // Arrange
        Audit audit = Running();

        // Act
        audit.Fail(RunId, "container_error", Reason, EndedAt);

        // Assert
        audit.FailureReason.ShouldBe(Reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void WhenFailedWithABlankReason_KeepsNoReason(string? reason)
    {
        // Arrange
        Audit audit = Running();

        // Act
        audit.Fail(RunId, "container_error", reason, EndedAt);

        // Assert
        audit.FailureReason.ShouldBeNull();
    }

    [Fact]
    public void WhenFailedAgainWithAnotherReason_KeepsTheFirstReason()
    {
        // Arrange
        Audit audit = Failed();

        // Act
        bool failed = audit.Fail(Guid.NewGuid(), "non_zero_exit", "The container exited with code 1.", EndedAt.AddHours(1));

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => failed.ShouldBeFalse(),
            () => audit.FailureReason.ShouldBe(Reason));
    }

    [Fact]
    public void WhenCompleted_IgnoresALateFailureReason()
    {
        // Arrange
        Audit audit = Completed();

        // Act
        bool failed = audit.Fail(Guid.NewGuid(), "non_zero_exit", "The container exited with code 1.", EndedAt.AddHours(1));

        // Assert
        audit.ShouldSatisfyAllConditions(
            () => failed.ShouldBeFalse(),
            () => audit.FailureReason.ShouldBeNull());
    }
}
