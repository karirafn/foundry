using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.Entities.PendingRestoreTests;

public sealed class Complete
{
    private static readonly DateTimeOffset RequestedAt = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    private static PendingRestore Requested() => PendingRestore.Request(
        MonitoredRepositoryId.New(),
        42,
        BranchName.From("feat/42-add-font"),
        CommitSha.From("4f0c1b5a9e2d3c4b5a69788796a5b4c3d2e1f0a9"),
        [new RevertedFileRestoreFile("fonts/a.woff2", "5555555555555555555555555555555555555555", new string('a', 64), "100644", null)],
        RequestedAt);

    [Fact]
    public void ARefusal_FinishesTheRequestAsRefused()
    {
        PendingRestore restore = Requested();
        RevertedFilesRestoreOutcome refused = new RevertedFilesRestoreOutcome.Refused(
            [new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.StaleHead, null)]);

        restore.Complete(refused, RequestedAt.AddMinutes(1));

        restore.ShouldSatisfyAllConditions(
            () => restore.Status.ShouldBe(PendingRestoreStatus.Refused),
            () => restore.Outcome.ShouldBe(refused),
            () => restore.CompletedAt.ShouldBe(RequestedAt.AddMinutes(1)));
    }

    [Fact]
    public void AFinishedRequest_CannotFinishAgain()
    {
        PendingRestore restore = Requested();
        restore.Complete(new RevertedFilesRestoreOutcome.Failed("unreachable"), RequestedAt.AddMinutes(1));

        Should.Throw<InvalidOperationException>(() =>
            restore.Complete(new RevertedFilesRestoreOutcome.Failed("again"), RequestedAt.AddMinutes(2)));
        restore.Outcome.ShouldBe(new RevertedFilesRestoreOutcome.Failed("unreachable"));
    }
}
