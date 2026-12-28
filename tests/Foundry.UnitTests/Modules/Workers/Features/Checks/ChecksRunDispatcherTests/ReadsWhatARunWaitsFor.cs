using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.UnitTests.Modules.Workers.Features.Rebasing.BranchRebaserTests;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Workers.Features.Checks.ChecksRunDispatcherTests.ChecksRunTestHost;

namespace Foundry.UnitTests.Modules.Workers.Features.Checks.ChecksRunDispatcherTests;

public sealed class ReadsWhatARunWaitsFor
{
    private const string ThirdCommit = "9876598765987659876598765987659876598765";

    [Fact]
    public async Task FindNewest_ReturnsTheIssuesMostRecentlyRequestedRun()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        await host.RequestAsync();
        host.RequestTime = Now.AddMinutes(5);
        ChecksRunId newest = await host.RequestAsync(OtherCommit);
        host.RequestTime = Now.AddMinutes(10);
        await host.RequestAsync(ThirdCommit, issueNumber: 8);

        // Act
        ChecksRunSnapshot? found = await host.FindNewestAsync();

        // Assert
        found.ShouldNotBeNull().Id.ShouldBe(newest);
    }

    [Fact]
    public async Task FindNewest_WhenTheIssueHasNoRun_ReturnsNull()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        await host.RequestAsync(issueNumber: 8);

        // Act
        ChecksRunSnapshot? found = await host.FindNewestAsync();

        // Assert
        found.ShouldBeNull();
    }

    [Fact]
    public async Task WhileDockerIsUnavailable_WaitsForDocker()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        host.Settings.ImageBuildStatus = ImageBuildStatus.Building;
        ChecksRunId id = await host.RequestAsync();
        host.Docker.Set(false);

        // Act
        ChecksRunWait? wait = await host.GetWaitAsync(id);

        // Assert
        wait.ShouldBe(new ChecksRunWait.Docker());
    }

    [Theory]
    [InlineData(ImageBuildStatus.Building)]
    [InlineData(ImageBuildStatus.Failed)]
    public async Task WhileTheWorkerImageIsNotReady_WaitsForTheWorkerImage(ImageBuildStatus status)
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        host.Settings.ImageBuildStatus = status;
        ChecksRunId id = await host.RequestAsync();

        // Act
        ChecksRunWait? wait = await host.GetWaitAsync(id);

        // Assert
        wait.ShouldBe(new ChecksRunWait.WorkerImage());
    }

    [Fact]
    public async Task BeforeTheRoleCatalogLoads_WaitsForTheWorkerImage()
    {
        // Arrange
        await using ChecksRunTestHost host = new(roleCatalog: StubWorkerRoleCatalogStore.Empty());
        ChecksRunId id = await host.RequestAsync();

        // Act
        ChecksRunWait? wait = await host.GetWaitAsync(id);

        // Assert
        wait.ShouldBe(new ChecksRunWait.WorkerImage());
    }

    [Fact]
    public async Task WhileTheProviderHostIsPaused_WaitsForTheProviderHost()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        ChecksRunId id = await host.RequestAsync();
        host.Pauses.PausedHosts = [new PausedHost(RebaserTestHost.Host, Now, ProbeAttempts: 1, Now.AddMinutes(1))];

        // Act
        ChecksRunWait? wait = await host.GetWaitAsync(id);

        // Assert
        wait.ShouldBe(new ChecksRunWait.ProviderHost());
    }

    [Fact]
    public async Task WhileAnotherRunIsRunning_WaitsForThatRun()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        await host.RequestAsync(issueNumber: 12);
        host.RequestTime = Now.AddMinutes(1);
        ChecksRunId id = await host.RequestAsync(OtherCommit);
        host.Container.Hold();
        Task running = host.TickAsync();
        await host.Container.Started;

        // Act
        ChecksRunWait? wait = await host.GetWaitAsync(id);

        // Assert
        host.Container.Release();
        await running;
        wait.ShouldBe(new ChecksRunWait.ChecksRun(RepositoryId.Value, 12));
    }

    [Fact]
    public async Task BehindAnOlderQueuedRun_WaitsForThatRun()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        await host.RequestAsync(issueNumber: 12);
        host.RequestTime = Now.AddMinutes(1);
        ChecksRunId id = await host.RequestAsync(OtherCommit);

        // Act
        ChecksRunWait? wait = await host.GetWaitAsync(id);

        // Assert
        wait.ShouldBe(new ChecksRunWait.ChecksRun(RepositoryId.Value, 12));
    }

    [Fact]
    public async Task WhenNothingHoldsIt_StartsShortly()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        ChecksRunId id = await host.RequestAsync();

        // Act
        ChecksRunWait? wait = await host.GetWaitAsync(id);

        // Assert
        wait.ShouldBe(new ChecksRunWait.StartingShortly());
    }

    [Fact]
    public async Task AFinishedRun_WaitsForNothing()
    {
        // Arrange
        await using ChecksRunTestHost host = new();
        ChecksRunId id = await host.RequestAsync();
        await host.TickAsync();

        // Act
        ChecksRunWait? wait = await host.GetWaitAsync(id);

        // Assert
        wait.ShouldBeNull();
    }
}
