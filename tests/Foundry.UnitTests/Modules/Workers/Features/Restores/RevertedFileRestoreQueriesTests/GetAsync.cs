using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Restores.RevertedFileRestoreQueriesTests;

public sealed class GetAsync : QueriesTestBase
{
    private static readonly DateTimeOffset Earlier = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Earlier.AddMinutes(5);

    private static readonly RevertedFileRestoreFile Font = new(
        "fonts/a.woff2",
        "5555555555555555555555555555555555555555",
        new string('a', 64),
        RevertedFileRestoreFile.RegularMode,
        restoredBlobId: null);

    private static readonly RevertedFileRestoreFile Logo = new(
        "img/logo.png",
        "6666666666666666666666666666666666666666",
        new string('b', 64),
        RevertedFileRestoreFile.RegularMode,
        restoredBlobId: null);

    private static readonly RevertedFileRestoreRefusal[] Refusals =
    [
        new(RevertedFileRestoreRefusalReason.BlobUnreachable, "fonts/a.woff2"),
        new(RevertedFileRestoreRefusalReason.PathChanged, "img/logo.png"),
    ];

    private static PendingRestore Requested(DateTimeOffset at, int issueNumber = IssueNumber) =>
        PendingRestore.Request(RepositoryId, issueNumber, BranchName.From("feat/42-add-font"), Head, [Font, Logo], at);

    private static PendingRestore Finished(DateTimeOffset at, RevertedFilesRestoreOutcome outcome)
    {
        PendingRestore restore = Requested(at);
        restore.Complete(outcome, at.AddMinutes(1));
        return restore;
    }

    [Fact]
    public async Task AnIssueWithNoRestore_IsNone()
    {
        // Arrange
        await SaveAsync(Requested(Earlier, issueNumber: 7));

        // Act
        RevertedFileRestoreStatus status = await Queries().GetAsync(RepositoryId, IssueNumber, TestContext.Current.CancellationToken);

        // Assert
        status.ShouldBe(new RevertedFileRestoreStatus.None());
    }

    [Fact]
    public async Task APendingRestore_IsPendingWithWhenItWasRequestedAndHowManyFiles()
    {
        // Arrange
        await SaveAsync(Requested(Earlier));

        // Act
        RevertedFileRestoreStatus status = await Queries().GetAsync(RepositoryId, IssueNumber, TestContext.Current.CancellationToken);

        // Assert
        status.ShouldBe(new RevertedFileRestoreStatus.Pending(Earlier, 2));
    }

    [Fact]
    public async Task ARefusedNewestRestore_IsRefusedWithItsReasons()
    {
        // Arrange
        await SaveAsync(Finished(Earlier, new RevertedFilesRestoreOutcome.Failed("unreachable")));
        await SaveAsync(Finished(Later, new RevertedFilesRestoreOutcome.Refused(Refusals)));

        // Act
        RevertedFileRestoreStatus status = await Queries().GetAsync(RepositoryId, IssueNumber, TestContext.Current.CancellationToken);

        // Assert
        status.ShouldBe(new RevertedFileRestoreStatus.Refused(Refusals));
    }

    [Fact]
    public async Task AFailedNewestRestore_IsFailedWithItsDetail()
    {
        // Arrange
        await SaveAsync(Finished(Earlier, new RevertedFilesRestoreOutcome.Refused(Refusals)));
        await SaveAsync(Finished(Later, new RevertedFilesRestoreOutcome.Failed("could not reach the repository")));

        // Act
        RevertedFileRestoreStatus status = await Queries().GetAsync(RepositoryId, IssueNumber, TestContext.Current.CancellationToken);

        // Assert
        status.ShouldBe(new RevertedFileRestoreStatus.Failed("could not reach the repository"));
    }

    [Fact]
    public async Task APushedNewestRestore_IsNone()
    {
        // Arrange
        await SaveAsync(Finished(Earlier, new RevertedFilesRestoreOutcome.Refused(Refusals)));
        await SaveAsync(Finished(Later, new RevertedFilesRestoreOutcome.Pushed(CommitSha.From("9a0f1e2d3c4b5a69788796a5b4c3d2e1f0a9b5c1"), 2)));

        // Act
        RevertedFileRestoreStatus status = await Queries().GetAsync(RepositoryId, IssueNumber, TestContext.Current.CancellationToken);

        // Assert
        status.ShouldBe(new RevertedFileRestoreStatus.None());
    }
}
