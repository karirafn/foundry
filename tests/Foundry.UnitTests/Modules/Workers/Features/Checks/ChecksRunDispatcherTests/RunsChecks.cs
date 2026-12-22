using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.Checks;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.UnitTests.Modules.Workers.Features.Rebasing.BranchRebaserTests;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Workers.Features.Checks.ChecksRunDispatcherTests.ChecksRunTestHost;

namespace Foundry.UnitTests.Modules.Workers.Features.Checks.ChecksRunDispatcherTests;

public sealed class RunsChecks
{
    private static ChecksAttempt CouldNotRun(ChecksRunFault fault = ChecksRunFault.CommandNotFound) =>
        new(new ChecksRunResult.CouldNotRun(fault), "godot: command not found");

    [Fact]
    public async Task RequestingACommitTwice_CreatesOneRun()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        ChecksRunId first = await host.RequestAsync();

        // Act
        ChecksRunId second = await host.RequestAsync();

        // Assert
        second.ShouldBe(first);
        (await host.RowsAsync()).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task RequestingANewCommit_CreatesANewRun()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        ChecksRunId first = await host.RequestAsync();

        // Act
        ChecksRunId second = await host.RequestAsync(OtherCommit);

        // Assert
        second.ShouldNotBe(first);
        (await host.RowsAsync()).Count.ShouldBe(2);
    }

    [Fact]
    public async Task AQueuedRun_BundlesTheCommitToItsOwnVolumeAndRunsItInTheWorkerImage()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        ChecksRunId id = await host.RequestAsync();

        // Act
        await host.TickAsync();

        // Assert
        PrepareRequest prepare = host.Publisher.Requests.ShouldHaveSingleItem();
        ChecksContainerRequest run = host.Container.Requests.ShouldHaveSingleItem();
        prepare.ShouldSatisfyAllConditions(
            () => prepare.HandOff.ShouldBe(HandOffVolume.ForChecksRun(id)),
            () => prepare.CloneUrl.ShouldBe(RebaserTestHost.CloneUrl),
            () => prepare.RunBranch.ShouldBeNull(),
            () => prepare.Review.ShouldBe(new ReviewTarget(BranchName.From(Branch), CommitSha.From(Commit))),
            () => run.RunId.ShouldBe(id),
            () => run.ImageTag.ShouldBe("foundry-worker:catalog"),
            () => run.Commit.ShouldBe(CommitSha.From(Commit)),
            () => run.NestedDocker.ShouldBeFalse(),
            () => host.Container.RemovedVolumes.ShouldBe([id]));
    }

    [Fact]
    public async Task AFinishedRun_StoresItsResultAndRaisesChecksRunFinished()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        host.Container.WithAttempts(new ChecksAttempt(new ChecksRunResult.Failed(1), "1 test failed"));
        ChecksRunId id = await host.RequestAsync();

        // Act
        await host.TickAsync();

        // Assert
        ChecksRunSnapshot snapshot = (await host.GetAsync(id)).ShouldNotBeNull();
        snapshot.State.ShouldBe(new ChecksRunState.Finished(new ChecksRunResult.Failed(1), Now, TimeSpan.Zero, "1 test failed"));
        host.Finished.ShouldBe([new ChecksRunFinished(id.Value, RepositoryId.Value, 7, Commit, new ChecksRunResult.Failed(1), Now)]);
    }

    [Fact]
    public async Task WithNestedDockerOn_TheContainerGetsADaemon()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        host.Settings.NestedDockerEnabled = true;
        await host.RequestAsync();

        // Act
        await host.TickAsync();

        // Assert
        host.Container.Requests.ShouldHaveSingleItem().NestedDocker.ShouldBeTrue();
    }

    [Fact]
    public async Task RunsOneAtATime_OldestRequestFirst()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        ChecksRunId oldest = await host.RequestAsync();
        await host.RequestAsync(OtherCommit);
        host.Container.Hold();
        Task first = host.TickAsync();
        await host.Container.Started;

        // Act
        Task second = host.TickAsync();
        host.Container.Release();
        await Task.WhenAll(first, second);

        // Assert
        host.Container.Requests.ShouldHaveSingleItem().RunId.ShouldBe(oldest);
    }

    [Fact]
    public async Task WhileDockerIsUnavailable_TheRunWaitsQueued()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        ChecksRunId id = await host.RequestAsync();
        host.Docker.Set(false);

        // Act
        await host.TickAsync();

        // Assert
        host.Container.Requests.ShouldBeEmpty();
        (await host.GetAsync(id)).ShouldNotBeNull().State.ShouldBe(new ChecksRunState.Queued());
    }

    [Theory]
    [InlineData(ImageBuildStatus.Building)]
    [InlineData(ImageBuildStatus.Failed)]
    public async Task WhileTheWorkerImageIsNotReady_TheRunWaitsQueued(ImageBuildStatus status)
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        host.Settings.ImageBuildStatus = status;
        ChecksRunId id = await host.RequestAsync();

        // Act
        await host.TickAsync();

        // Assert
        host.Container.Requests.ShouldBeEmpty();
        (await host.GetAsync(id)).ShouldNotBeNull().State.ShouldBe(new ChecksRunState.Queued());
    }

    [Fact]
    public async Task BeforeTheRoleCatalogLoads_TheRunWaitsQueued()
    {
        // Arrange
        await using ChecksRunTestHost host = new(roleCatalog: StubWorkerRoleCatalogStore.Empty());
        await host.RequestAsync();

        // Act
        await host.TickAsync();

        // Assert
        host.Container.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhileTheProviderHostIsPaused_TheRunWaitsAndRunsOnceItResumes()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        await host.RequestAsync();
        host.Pauses.PausedHosts = [new PausedHost(RebaserTestHost.Host, Now, ProbeAttempts: 1, Now.AddMinutes(1))];
        await host.TickAsync();
        host.Container.Requests.ShouldBeEmpty();

        // Act
        host.Pauses.PausedHosts = [];
        await host.TickAsync();

        // Assert
        host.Container.Requests.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AClaudeUsagePause_DoesNotHoldTheRun()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        host.Pauses.UsageLimitResetsAt = Now.AddHours(2);
        await host.RequestAsync();

        // Act
        await host.TickAsync();

        // Assert
        host.Container.Requests.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AFirstCouldNotRun_IsRetriedOnceBeforeItIsFinal()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        host.Container.WithAttempts(CouldNotRun(), CouldNotRun());
        ChecksRunId id = await host.RequestAsync();
        await host.TickAsync();
        (await host.GetAsync(id)).ShouldNotBeNull().State.ShouldBe(new ChecksRunState.Queued());
        host.Finished.ShouldBeEmpty();

        // Act
        await host.TickAsync();
        await host.TickAsync();

        // Assert
        host.Container.Requests.Count.ShouldBe(2);
        host.Finished.ShouldHaveSingleItem().Result.ShouldBe(new ChecksRunResult.CouldNotRun(ChecksRunFault.CommandNotFound));
    }

    [Fact]
    public async Task AFailedBundle_CouldNotRunWithoutStartingTheContainer()
    {
        // Arrange
        await using ChecksRunTestHost host = new(
            new FakePublisher(new PrepareOutcome.Failed(new FailureReason.FetchFailed("refs/heads/feat/7 not found"))));
        ChecksRunId id = await host.RequestAsync();

        // Act
        await host.TickAsync();
        await host.TickAsync();

        // Assert
        host.Container.Requests.ShouldBeEmpty();
        ChecksRunState.Finished finished = (await host.GetAsync(id)).ShouldNotBeNull().State.ShouldBeOfType<ChecksRunState.Finished>();
        finished.ShouldSatisfyAllConditions(
            () => finished.Result.ShouldBe(new ChecksRunResult.CouldNotRun(ChecksRunFault.BundleFailed)),
            () => finished.LogTail.ShouldContain("refs/heads/feat/7 not found"));
    }

    [Fact]
    public async Task ARunARestartInterrupted_RunsAgainAfterLeftoversAreRemovedAndKeepsItsRetry()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        host.Container.WithAttempts(CouldNotRun(), new ChecksAttempt(new ChecksRunResult.Passed(), "ok"));
        ChecksRunId id = await host.RequestAsync();
        await host.InterruptAsync();
        host.Container.Calls.Clear();

        // Act
        await host.TickAsync();
        await host.TickAsync();

        // Assert
        host.Container.Calls.ShouldBe(["remove-leftovers", "run", "remove-leftovers", "run"]);
        host.Finished.ShouldHaveSingleItem().Result.ShouldBe(new ChecksRunResult.Passed());
        (await host.GetAsync(id)).ShouldNotBeNull().State.ShouldBeOfType<ChecksRunState.Finished>();
    }

    [Fact]
    public async Task RunningAFinishedCouldNotRunAgain_RunsItOnceMoreWithNoAutomaticRetry()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        host.Container.WithAttempts(CouldNotRun(), CouldNotRun(), CouldNotRun());
        ChecksRunId id = await host.RequestAsync();
        await host.TickAsync();
        await host.TickAsync();

        // Act
        ChecksRunAgainOutcome outcome = await host.RunAgainAsync(id);
        await host.TickAsync();
        await host.TickAsync();

        // Assert
        outcome.ShouldBe(ChecksRunAgainOutcome.Queued);
        host.Container.Requests.Count.ShouldBe(3);
        host.Finished.Count.ShouldBe(2);
    }

    [Fact]
    public async Task RunningAPassedRunAgain_ChangesNothing()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        ChecksRunId id = await host.RequestAsync();
        await host.TickAsync();

        // Act
        ChecksRunAgainOutcome outcome = await host.RunAgainAsync(id);

        // Assert
        outcome.ShouldBe(ChecksRunAgainOutcome.NotCouldNotRun);
        (await host.GetAsync(id)).ShouldNotBeNull().State.ShouldBeOfType<ChecksRunState.Finished>();
    }

    [Fact]
    public async Task RunningAnUnknownRunAgain_IsNotFound()
    {
        // Arrange
        await using ChecksRunTestHost host = new();

        // Act
        ChecksRunAgainOutcome outcome = await host.RunAgainAsync(ChecksRunId.New());

        // Assert
        outcome.ShouldBe(ChecksRunAgainOutcome.NotFound);
    }

    [Fact]
    public async Task TheRunsSourceTokenPassesTheProxyOnlyWhileTheRunIsRunning()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        Guid? whileRunning = null;
        RunSourceTokenHash? hash = null;
        host.Container.During = async request =>
        {
            hash = request.SourceToken.Hash;
            whileRunning = await host.FindLiveRunRepositoryAsync(request.SourceToken.Hash);
        };
        await host.RequestAsync();

        // Act
        await host.TickAsync();

        // Assert
        whileRunning.ShouldBe(RepositoryId.Value);
        (await host.FindLiveRunRepositoryAsync(hash!.Value)).ShouldBeNull();
    }
}
