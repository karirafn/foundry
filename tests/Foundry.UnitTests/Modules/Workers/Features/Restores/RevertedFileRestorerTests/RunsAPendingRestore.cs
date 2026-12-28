using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.DockerAvailability;
using Foundry.Modules.Workers.Features.Publisher.Restore;
using Foundry.Modules.Workers.Features.Restores;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.UnitTests.Modules.Workers.Features.Rebasing.BranchRebaserTests;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Workers.Features.Restores.RevertedFileRestorerTests.RestoreFixtures;

namespace Foundry.UnitTests.Modules.Workers.Features.Restores.RevertedFileRestorerTests;

public sealed class RunsAPendingRestore
{
    private static readonly DateTimeOffset PausedAt = new(2026, 12, 17, 8, 0, 0, TimeSpan.Zero);

    private static readonly RevertedFileRestoreRefusal StaleHead = new(RevertedFileRestoreRefusalReason.StaleHead, null);

    [Fact]
    public async Task APendingRestore_RunsThePublisherWithTheResolvedTokenIdentityLimitsAndTheRequest()
    {
        // Arrange
        await using RestorerTestHost host = new();
        await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font, Logo]);

        // Act
        await host.Restorer.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        RestoreRequest request = host.Publisher.RestoreRequests.ShouldHaveSingleItem();
        request.ShouldSatisfyAllConditions(
            () => request.CloneUrl.ShouldBe(RebaserTestHost.CloneUrl),
            () => request.GitPat.ShouldBe(RebaserTestHost.Token),
            () => request.Branch.ShouldBe(BranchName.From(Branch)),
            () => request.ExpectedHead.ShouldBe(CommitSha.From(Head)),
            () => request.Files.ShouldBe([Font, Logo]),
            () => request.Identity.Name.ShouldBe("Octo Cat"),
            () => request.Identity.Email.ShouldBe("1+octocat@users.noreply.github.com"),
            () => request.Limits.MemoryLimitMb.ShouldBe(8192),
            () => request.Limits.CpuLimit.ShouldBe(2.0),
            () => request.Limits.PidsLimit.ShouldBe(512));
    }

    [Fact]
    public async Task APushedRestore_IsStoredAsPushedAndRaisesItsOutcome()
    {
        // Arrange
        await using RestorerTestHost host = new(new FakePublisher().WithRestoreOutcomes(
            new RestoreOutcome.Pushed(CommitSha.From(NewHead), 2)));
        await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font, Logo]);

        // Act
        await host.Restorer.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        RevertedFilesRestoreOutcome expected = new RevertedFilesRestoreOutcome.Pushed(CommitSha.From(NewHead), 2);
        PendingRestore row = (await host.RowsAsync()).ShouldHaveSingleItem();
        row.ShouldSatisfyAllConditions(
            () => row.Status.ShouldBe(PendingRestoreStatus.Pushed),
            () => row.Outcome.ShouldBe(expected),
            () => row.CompletedAt.ShouldBe(RestorerTestHost.Now));
        host.Completed.ShouldHaveSingleItem().ShouldBe(new RevertedFilesRestoreCompleted(RepositoryId, 42, expected));
    }

    [Fact]
    public async Task ARefusedRestore_IsStoredAsRefusedWithEachReasonAndRaisesItsOutcome()
    {
        // Arrange
        RevertedFileRestoreRefusal[] reasons =
        [
            new(RevertedFileRestoreRefusalReason.BlobUnreachable, Font.Path),
            new(RevertedFileRestoreRefusalReason.PathChanged, Logo.Path),
        ];
        await using RestorerTestHost host = new(new FakePublisher().WithRestoreOutcomes(new RestoreOutcome.Refused(reasons)));
        await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font, Logo]);

        // Act
        await host.Restorer.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        PendingRestore row = (await host.RowsAsync()).ShouldHaveSingleItem();
        row.Status.ShouldBe(PendingRestoreStatus.Refused);
        row.Outcome.ShouldBe(new RevertedFilesRestoreOutcome.Refused(reasons));
        host.Completed.ShouldHaveSingleItem().Outcome.ShouldBe(new RevertedFilesRestoreOutcome.Refused(reasons));
    }

    [Fact]
    public async Task AFailedRestore_IsStoredAsFailedWithItsDetail()
    {
        // Arrange
        await using RestorerTestHost host = new(new FakePublisher().WithRestoreOutcomes(
            new RestoreOutcome.Failed("could not reach the repository")));
        await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font]);

        // Act
        await host.Restorer.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        PendingRestore row = (await host.RowsAsync()).ShouldHaveSingleItem();
        row.Status.ShouldBe(PendingRestoreStatus.Failed);
        host.Completed.ShouldHaveSingleItem().Outcome.ShouldBe(new RevertedFilesRestoreOutcome.Failed("could not reach the repository"));
    }

    [Fact]
    public async Task ARepositoryWithNoAccountToken_FailsTheRestoreWithoutRunningThePublisher()
    {
        // Arrange
        await using RestorerTestHost host = new(hasDispatchInfo: false);
        await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font]);

        // Act
        await host.Restorer.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Publisher.RestoreRequests.ShouldBeEmpty();
        (await host.RowsAsync()).ShouldHaveSingleItem().Status.ShouldBe(PendingRestoreStatus.Failed);
        host.Completed.ShouldHaveSingleItem().Outcome.ShouldBeOfType<RevertedFilesRestoreOutcome.Failed>();
    }

    [Fact]
    public async Task AFailedIdentityRead_FailsTheRestoreNamingIt()
    {
        // Arrange
        await using RestorerTestHost host = new(publishingCommands: new RecordingRunPublishingCommands
        {
            IdentityError = new Error("identity", "the provider answered 502"),
        });
        await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font]);

        // Act
        await host.Restorer.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Publisher.RestoreRequests.ShouldBeEmpty();
        host.Completed.ShouldHaveSingleItem().Outcome.ShouldBeOfType<RevertedFilesRestoreOutcome.Failed>()
            .Detail.ShouldContain("the provider answered 502");
    }

    [Fact]
    public async Task WhileDockerIsUnavailable_TheRestoreStaysPendingAndRaisesNothing()
    {
        // Arrange
        await using RestorerTestHost host = new();
        host.Docker.Set(false);
        await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font]);

        // Act
        await host.Restorer.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Publisher.RestoreRequests.ShouldBeEmpty();
        host.Completed.ShouldBeEmpty();
        (await host.RowsAsync()).ShouldHaveSingleItem().Status.ShouldBe(PendingRestoreStatus.Pending);
    }

    [Fact]
    public async Task ARestoreOnAPausedHost_StaysPendingAndRunsOnceTheHostResumes()
    {
        // Arrange
        await using RestorerTestHost host = new(new FakePublisher().WithRestoreOutcomes(new RestoreOutcome.Refused([StaleHead])));
        host.Pauses.PausedHosts = [new PausedHost(RebaserTestHost.Host, PausedAt, ProbeAttempts: 1, PausedAt.AddMinutes(1))];
        await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font]);
        await host.Restorer.TickForTest(TestContext.Current.CancellationToken);
        host.Publisher.RestoreRequests.ShouldBeEmpty();
        (await host.RowsAsync()).ShouldHaveSingleItem().Status.ShouldBe(PendingRestoreStatus.Pending);
        host.Pauses.PausedHosts = [];

        // Act
        await host.Restorer.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Completed.ShouldHaveSingleItem().Outcome.ShouldBe(new RevertedFilesRestoreOutcome.Refused([StaleHead]));
    }

    [Fact]
    public async Task ARestoreLeftPendingByARestart_RunsOnTheNewRestorersFirstPass()
    {
        // Arrange
        await using RestorerTestHost host = new(new FakePublisher().WithRestoreOutcomes(new RestoreOutcome.Refused([StaleHead])));
        host.Docker.Set(false);
        await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font]);
        await host.Restorer.TickForTest(TestContext.Current.CancellationToken);
        host.Docker.Set(true);
        using RevertedFileRestorer restarted = new(
            host.ScopeFactory,
            host.Docker,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<RevertedFileRestorer>.Instance);

        // Act
        await restarted.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Publisher.RestoreRequests.ShouldHaveSingleItem();
        (await host.RowsAsync()).ShouldHaveSingleItem().Status.ShouldBe(PendingRestoreStatus.Refused);
    }

    [Fact]
    public async Task ARestoreThatThrows_StaysPendingAndRunsAgainOnTheNextPass()
    {
        // Arrange
        int calls = 0;
        FakePublisher publisher = new FakePublisher()
            .WithRestoreOutcomes(new RestoreOutcome.Refused([StaleHead]), new RestoreOutcome.Refused([StaleHead]))
            .WithRestoreHook((_, _) => ++calls == 1 ? throw new InvalidOperationException("Docker hiccup") : Task.CompletedTask);
        await using RestorerTestHost host = new(publisher);
        await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font]);
        await host.Restorer.TickForTest(TestContext.Current.CancellationToken);
        host.Completed.ShouldBeEmpty();
        (await host.RowsAsync()).ShouldHaveSingleItem().Status.ShouldBe(PendingRestoreStatus.Pending);

        // Act
        await host.Restorer.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Publisher.RestoreRequests.Count.ShouldBe(2);
        host.Completed.ShouldHaveSingleItem();
        (await host.RowsAsync()).ShouldHaveSingleItem().Status.ShouldBe(PendingRestoreStatus.Refused);
    }

    [Fact]
    public async Task AFinishedRestore_IsNeverRunAgain()
    {
        // Arrange
        await using RestorerTestHost host = new(new FakePublisher().WithRestoreOutcomes(new RestoreOutcome.Refused([StaleHead])));
        await host.RequestAsync(RepositoryId, 42, Branch, Head, [Font]);
        await host.Restorer.TickForTest(TestContext.Current.CancellationToken);

        // Act
        await host.Restorer.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Publisher.RestoreRequests.ShouldHaveSingleItem();
        host.Completed.ShouldHaveSingleItem();
    }
}
