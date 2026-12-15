using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.Rebasing;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Rebasing.BranchRebaserTests;

public sealed class HoldsAndDeduplicatesRequests
{
    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    private static readonly DateTimeOffset EnteredAt = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private const string CheckKey = "pr-head:default-head";

    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 5, 0, TimeSpan.Zero);

    [Fact]
    public async Task ARequestOnAPausedHost_StaysQueuedAndRaisesNothing()
    {
        // Arrange
        await using RebaserTestHost host = new();
        host.Pauses.PausedHosts = [new PausedHost(RebaserTestHost.Host, Now, ProbeAttempts: 1, Now.AddMinutes(1))];
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Publisher.RebaseRequests.ShouldBeEmpty();
        host.Completed.ShouldBeEmpty();
        host.Rebaser.Queued.ShouldHaveSingleItem().Episode.IssueNumber.ShouldBe(42);
    }

    [Fact]
    public async Task ARequestHeldByAPausedHost_RunsOnceTheHostResumes()
    {
        // Arrange
        await using RebaserTestHost host = new();
        host.Pauses.PausedHosts = [new PausedHost(RebaserTestHost.Host, Now, ProbeAttempts: 1, Now.AddMinutes(1))];
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);
        host.Pauses.PausedHosts = [];

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Completed.ShouldHaveSingleItem().IssueNumber.ShouldBe(42);
        host.Rebaser.Queued.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARequestOnAnotherHostThanThePausedOne_Runs()
    {
        // Arrange
        await using RebaserTestHost host = new();
        host.Pauses.PausedHosts = [new PausedHost("gitlab.com", Now, ProbeAttempts: 1, Now.AddMinutes(1))];
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Completed.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ARequestWhileDockerIsUnavailable_StaysQueuedAndRaisesNothing()
    {
        // Arrange
        await using RebaserTestHost host = new();
        host.Docker.Set(false);
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Publisher.RebaseRequests.ShouldBeEmpty();
        host.Completed.ShouldBeEmpty();
        host.Rebaser.Queued.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ARequestHeldWhileDockerWasUnavailable_RunsOnceDockerReturns()
    {
        // Arrange
        await using RebaserTestHost host = new();
        host.Docker.Set(false);
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);
        host.Docker.Set(true);

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Completed.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ARepeatedRequestWhileQueued_IsANoOp()
    {
        // Arrange
        await using RebaserTestHost host = new();
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Publisher.RebaseRequests.ShouldHaveSingleItem();
        host.Completed.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ARepeatedRequestWhileRunning_IsANoOp()
    {
        // Arrange
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakePublisher publisher = new FakePublisher().WithRebaseHook(async (_, cancellationToken) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
        });
        await using RebaserTestHost host = new(publisher);
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);
        Task firstPass = host.Rebaser.TickForTest(TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);
        Queued(host).ShouldBeEmpty();
        release.SetResult();
        await firstPass;
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Publisher.RebaseRequests.ShouldHaveSingleItem();
        host.Completed.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ARequestForTheSameIssueInANewEpisode_IsQueuedBesideTheFirst()
    {
        // Arrange
        await using RebaserTestHost host = new();
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt.AddHours(1), "feat/42-add-retry", TestContext.Current.CancellationToken);
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Completed.Select(completed => completed.EnteredRebasePendingAt).Order().ShouldBe([EnteredAt, EnteredAt.AddHours(1)]);
    }

    [Fact]
    public async Task ARequestAfterItsEpisodeCompleted_RunsAgain()
    {
        // Arrange
        await using RebaserTestHost host = new();
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Completed.Count.ShouldBe(2);
    }

    [Fact]
    public async Task ACheckRequestOnAPausedHost_StaysQueuedAndRaisesNothing()
    {
        // Arrange
        await using RebaserTestHost host = new();
        host.Pauses.PausedHosts = [new PausedHost(RebaserTestHost.Host, Now, ProbeAttempts: 1, Now.AddMinutes(1))];
        await host.Rebaser.RequestCheckAsync(RepositoryId, 42, "feat/42-add-retry", CheckKey, TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Publisher.RebaseRequests.ShouldBeEmpty();
        host.Completed.ShouldBeEmpty();
        host.Rebaser.Queued.ShouldHaveSingleItem().Episode.ShouldBe(new BranchRebaseKey.CheckEpisode(RepositoryId, 42, CheckKey));
    }

    [Fact]
    public async Task ACheckRequestWhileDockerIsUnavailable_StaysQueuedAndRaisesNothing()
    {
        // Arrange
        await using RebaserTestHost host = new();
        host.Docker.Set(false);
        await host.Rebaser.RequestCheckAsync(RepositoryId, 42, "feat/42-add-retry", CheckKey, TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Publisher.RebaseRequests.ShouldBeEmpty();
        host.Completed.ShouldBeEmpty();
        host.Rebaser.Queued.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ARepeatedCheckRequestWhileQueued_IsANoOp()
    {
        // Arrange
        await using RebaserTestHost host = new();
        await host.Rebaser.RequestCheckAsync(RepositoryId, 42, "feat/42-add-retry", CheckKey, TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.RequestCheckAsync(RepositoryId, 42, "feat/42-add-retry", CheckKey, TestContext.Current.CancellationToken);
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Publisher.RebaseRequests.ShouldHaveSingleItem();
        host.Completed.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ARepeatedCheckRequestWhileRunning_IsANoOp()
    {
        // Arrange
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakePublisher publisher = new FakePublisher().WithRebaseHook(async (_, cancellationToken) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
        });
        await using RebaserTestHost host = new(publisher);
        await host.Rebaser.RequestCheckAsync(RepositoryId, 42, "feat/42-add-retry", CheckKey, TestContext.Current.CancellationToken);
        Task firstPass = host.Rebaser.TickForTest(TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.RequestCheckAsync(RepositoryId, 42, "feat/42-add-retry", CheckKey, TestContext.Current.CancellationToken);
        Queued(host).ShouldBeEmpty();
        release.SetResult();
        await firstPass;
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Publisher.RebaseRequests.ShouldHaveSingleItem();
        host.Completed.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ACheckRequestWithAnotherCheckKey_IsQueuedBesideTheFirst()
    {
        // Arrange
        await using RebaserTestHost host = new();
        await host.Rebaser.RequestCheckAsync(RepositoryId, 42, "feat/42-add-retry", CheckKey, TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.RequestCheckAsync(RepositoryId, 42, "feat/42-add-retry", "pr-head:moved-default-head", TestContext.Current.CancellationToken);
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Completed.Select(completed => completed.CheckKey).Order().ShouldBe([CheckKey, "pr-head:moved-default-head"]);
    }

    [Fact]
    public async Task ACheckAndARebaseForTheSameIssue_AreBothQueued()
    {
        // Arrange
        await using RebaserTestHost host = new();
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.RequestCheckAsync(RepositoryId, 42, "feat/42-add-retry", CheckKey, TestContext.Current.CancellationToken);
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Publisher.RebaseRequests.Select(request => request.CheckOnly).Order().ShouldBe([false, true]);
        host.Completed.Select(completed => completed.CheckKey).Order().ShouldBe([null, CheckKey]);
    }

    private static IReadOnlyList<Foundry.Modules.Workers.Features.Rebasing.BranchRebaseRequest> Queued(RebaserTestHost host) =>
        host.Rebaser.Queued;
}
