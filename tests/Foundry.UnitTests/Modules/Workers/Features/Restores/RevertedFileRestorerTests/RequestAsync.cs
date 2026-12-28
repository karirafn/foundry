using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.Publisher.Restore;
using Foundry.Shared;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Workers.Features.Restores.RevertedFileRestorerTests.RestoreFixtures;

namespace Foundry.UnitTests.Modules.Workers.Features.Restores.RevertedFileRestorerTests;

public sealed class RequestAsync
{
    [Fact]
    public async Task ARequest_RecordsOnePendingRestoreWithItsBranchHeadAndFiles()
    {
        // Arrange
        await using RestorerTestHost host = new();

        // Act
        RevertedFileRestoreId id = await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font, Logo]);

        // Assert
        PendingRestore row = (await host.RowsAsync()).ShouldHaveSingleItem();
        row.ShouldSatisfyAllConditions(
            () => row.Id.ShouldBe(id),
            () => row.RepositoryId.ShouldBe(RepositoryId),
            () => row.IssueNumber.ShouldBe(42),
            () => row.Branch.ShouldBe(BranchName.From(Branch)),
            () => row.ExpectedHead.ShouldBe(CommitSha.From(Head)),
            () => row.Files.ShouldBe([Font, Logo]),
            () => row.RequestedAt.ShouldBe(RestorerTestHost.Now),
            () => row.Status.ShouldBe(PendingRestoreStatus.Pending),
            () => row.Outcome.ShouldBeNull());
    }

    [Fact]
    public async Task ARequestWhileTheIssueHasAPendingRestore_IsANoOpReturningThePendingRestoresId()
    {
        // Arrange
        await using RestorerTestHost host = new();
        RevertedFileRestoreId first = await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font]);

        // Act
        RevertedFileRestoreId second = await host.RequestAsync(RepositoryId, 42, Branch, Head, [Logo]);

        // Assert
        second.ShouldBe(first);
        (await host.RowsAsync()).ShouldHaveSingleItem().Files.ShouldBe([Font]);
    }

    [Fact]
    public async Task ARequestForAnotherIssue_RecordsItsOwnPendingRestore()
    {
        // Arrange
        await using RestorerTestHost host = new();
        RevertedFileRestoreId first = await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font]);

        // Act
        RevertedFileRestoreId other = await host.RequestAsync(RepositoryId, 43, "feat/43-add-logo", Head, [Font]);

        // Assert
        other.ShouldNotBe(first);
        (await host.RowsAsync()).Count.ShouldBe(2);
    }

    [Fact]
    public async Task ARequestAfterTheIssuesRestoreFinished_RecordsANewPendingRestore()
    {
        // Arrange
        await using RestorerTestHost host = new(new FakePublisher().WithRestoreOutcomes(new RestoreOutcome.Failed("unreachable")));
        RevertedFileRestoreId first = await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font]);
        await host.Restorer.TickForTest(TestContext.Current.CancellationToken);

        // Act
        RevertedFileRestoreId second = await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font]);

        // Assert
        second.ShouldNotBe(first);
        (await host.RowsAsync()).Select(row => (row.Id, row.Status)).ShouldBe(
            [(first, PendingRestoreStatus.Failed), (second, PendingRestoreStatus.Pending)],
            ignoreOrder: true);
    }

    [Fact]
    public async Task ARequestWithNoFile_IsRejectedAndRecordsNothing()
    {
        // Arrange
        await using RestorerTestHost host = new();

        // Act
        Func<Task> request = () => host.RequestAsync(RepositoryId, 42, Branch, Head, []);

        // Assert
        await request.ShouldThrowAsync<ArgumentException>();
        (await host.RowsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task ARequestListingAPathTwice_IsRejected()
    {
        // Arrange
        await using RestorerTestHost host = new();

        // Act
        Func<Task> request = () => host.RequestAsync(RepositoryId, 42, Branch, Head, [Font, Font]);

        // Assert
        await request.ShouldThrowAsync<ArgumentException>();
    }

    [Theory]
    [InlineData("HEAD~1")]
    [InlineData("4F0C1B5A9E2D3C4B5A69788796A5B4C3D2E1F0A9")]
    public async Task ARequestWhoseExpectedHeadIsNotACommitSha_IsRejected(string head)
    {
        // Arrange
        await using RestorerTestHost host = new();

        // Act
        Func<Task> request = () => host.RequestAsync(RepositoryId, 42, Branch, head, [Font]);

        // Assert
        await request.ShouldThrowAsync<ArgumentException>();
    }
}
