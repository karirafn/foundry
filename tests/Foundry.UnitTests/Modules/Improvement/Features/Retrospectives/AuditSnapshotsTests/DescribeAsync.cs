using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Features.Retrospectives;
using Foundry.Modules.Monitoring.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.Retrospectives.AuditSnapshotsTests;

public sealed class DescribeAsync
{
    private static readonly DateTimeOffset OpenedAt = new(2026, 12, 7, 12, 12, 30, TimeSpan.Zero);
    private static readonly Guid SourceRepositoryId = Guid.NewGuid();
    private static readonly Guid RunId = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Audit Open(Guid? sourceRepositoryId) =>
        Audit.Open(
            AuditId.New(),
            MetricsPacketId.New(),
            new AuditInput(
                "{}",
                "[]",
                null,
                null,
                [],
                [],
                sourceRepositoryId,
                sourceRepositoryId is null ? SourceUnavailableReasons.RepositoryUnset : null),
            OpenedAt);

    private static Task<AuditSnapshot> SnapshotAsync(Audit audit, params EligibleRepository[] eligible) =>
        new AuditSnapshots(new RecordingAuditBroadcaster.StubRepositoryEligibility(eligible)).DescribeAsync(audit, Ct);

    [Fact]
    public async Task WhenTheSourceRepositoryIsEligible_NamesItsHost()
    {
        // Arrange
        Audit audit = Open(SourceRepositoryId);

        // Act
        AuditSnapshot snapshot = await SnapshotAsync(audit, new EligibleRepository(SourceRepositoryId, 0, 1, "gitlab.example.com"));

        // Assert
        snapshot.SourceHost.ShouldBe("gitlab.example.com");
    }

    [Fact]
    public async Task WhenTheSourceRepositoryIsNotEligible_NamesNoHost()
    {
        // Arrange
        Audit audit = Open(SourceRepositoryId);

        // Act
        AuditSnapshot snapshot = await SnapshotAsync(audit, new EligibleRepository(Guid.NewGuid(), 0, 1, "github.com"));

        // Assert
        snapshot.SourceHost.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTheAuditHasNoSourceRepository_NamesNoHostAndTheReasonItsInputFixed()
    {
        // Arrange
        Audit audit = Open(sourceRepositoryId: null);

        // Act
        AuditSnapshot snapshot = await SnapshotAsync(audit, new EligibleRepository(SourceRepositoryId, 0, 1, "github.com"));

        // Assert
        snapshot.ShouldSatisfyAllConditions(
            () => snapshot.SourceHost.ShouldBeNull(),
            () => snapshot.SourceUnavailableReason.ShouldBe(SourceUnavailableReasons.RepositoryUnset));
    }

    [Fact]
    public async Task WhenClaimed_CarriesTheReasonItsInputFixed()
    {
        // Arrange
        Audit audit = Open(sourceRepositoryId: null);
        audit.Claim(RunId, OpenedAt.AddMinutes(8));

        // Act
        AuditSnapshot snapshot = await SnapshotAsync(audit);

        // Assert
        snapshot.ShouldSatisfyAllConditions(
            () => snapshot.Status.ShouldBe("claimed"),
            () => snapshot.Result.ShouldBe("running"),
            () => snapshot.SourceUnavailableReason.ShouldBe(SourceUnavailableReasons.RepositoryUnset));
    }

    [Fact]
    public async Task OnceRunning_CarriesTheReasonTheRunReported()
    {
        // Arrange
        Audit audit = Open(SourceRepositoryId);
        audit.Begin(RunId, commit: null, SourceUnavailableReasons.CommitNotOnRemote, OpenedAt.AddMinutes(9));

        // Act
        AuditSnapshot snapshot = await SnapshotAsync(audit);

        // Assert
        snapshot.ShouldSatisfyAllConditions(
            () => snapshot.Status.ShouldBe("running"),
            () => snapshot.Result.ShouldBe("running"),
            () => snapshot.RunStartedAt.ShouldBe(OpenedAt.AddMinutes(9)),
            () => snapshot.SourceUnavailableReason.ShouldBe(SourceUnavailableReasons.CommitNotOnRemote));
    }

    [Fact]
    public async Task WhenRequested_ReadsAsRunning()
    {
        // Arrange
        Audit audit = Open(sourceRepositoryId: null);

        // Act
        AuditSnapshot snapshot = await SnapshotAsync(audit);

        // Assert
        snapshot.ShouldSatisfyAllConditions(
            () => snapshot.Status.ShouldBe("requested"),
            () => snapshot.Result.ShouldBe("running"),
            () => snapshot.StartedAt.ShouldBe(OpenedAt),
            () => snapshot.ClaimedAt.ShouldBeNull(),
            () => snapshot.WorkerRunId.ShouldBeNull(),
            () => snapshot.Counts.ShouldBeNull(),
            () => snapshot.Summary.ShouldBeNull(),
            () => snapshot.Friction.ShouldBeEmpty(),
            () => snapshot.FailedDuring.ShouldBeNull(),
            () => snapshot.FailureReason.ShouldBeNull());
    }

    [Fact]
    public async Task WhenCompleted_CarriesTheVerdictsSummaryAndFriction()
    {
        // Arrange
        Audit audit = Open(sourceRepositoryId: null);
        audit.Complete(
            RunId,
            commit: null,
            "Runs time out on large repositories.",
            [new AuditFriction("environment", "Slow clone")],
            new AuditCounts(0, 0, 0, 0, 0),
            OpenedAt.AddHours(1));

        // Act
        AuditSnapshot snapshot = await SnapshotAsync(audit);

        // Assert
        snapshot.ShouldSatisfyAllConditions(
            () => snapshot.Summary.ShouldBe("Runs time out on large repositories."),
            () => snapshot.Friction.ShouldBe([new AuditSnapshotFriction("environment", "Slow clone")]),
            () => snapshot.FailedDuring.ShouldBeNull());
    }

    [Fact]
    public async Task WhenFailed_NamesTheStatusItFailedDuring()
    {
        // Arrange
        Audit audit = Open(sourceRepositoryId: null);
        audit.Claim(RunId, OpenedAt.AddMinutes(8));
        audit.Begin(RunId, "abc123", null, OpenedAt.AddMinutes(9));
        audit.Fail(RunId, "timed_out", null, OpenedAt.AddHours(1));

        // Act
        AuditSnapshot snapshot = await SnapshotAsync(audit);

        // Assert
        snapshot.ShouldSatisfyAllConditions(
            () => snapshot.FailedDuring.ShouldBe("running"),
            () => snapshot.Summary.ShouldBeNull(),
            () => snapshot.Friction.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenFailedWithAReason_CarriesTheReason()
    {
        // Arrange
        Audit audit = Open(sourceRepositoryId: null);
        audit.Fail(RunId, "container_error", "The Publisher exited with code 255.", OpenedAt.AddHours(1));

        // Act
        AuditSnapshot snapshot = await SnapshotAsync(audit);

        // Assert
        snapshot.FailureReason.ShouldBe("The Publisher exited with code 255.");
    }
}
