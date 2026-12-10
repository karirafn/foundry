using System.Net;

using Docker.DotNet;
using Docker.DotNet.Models;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Infrastructure;
using Foundry.Shared.Infrastructure.Docker;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Shared.Infrastructure.Docker;

/// <summary>
/// Only a real daemon shows that files uploaded into a created container under the Publisher's hardening (read-only
/// root filesystem, every capability dropped, no-new-privileges) land on the Hand-off volume with the owner the tar
/// header names, so the unprivileged container can still write beside them, and that the env-length guard stops an
/// over-long string before any container exists. These tests skip cleanly when no daemon is reachable.
/// </summary>
public sealed class WhenCreatedWithFiles : IAsyncLifetime
{
    private const string ImageRepository = "alpine";
    private const string ImageTag = "latest";
    private const string Image = $"{ImageRepository}:{ImageTag}";
    private const string TestLabelKey = "foundry.test-run";
    private const int PublisherUid = 10001;
    private const int PacketBytes = 400 * 1024;

    private const string Probe =
        "set -e; "
        + "echo \"bytes=$(wc -c < /handoff/in/audit/packet.json)\"; "
        + "stat -c 'stat=%n:%u:%g:%a' /handoff/in /handoff/in/audit /handoff/in/audit/packet.json; "
        + "touch /handoff/in/source.bundle && echo wrote=source.bundle";

    private readonly string _testRun = Guid.NewGuid().ToString("N");

    private DockerClientConfiguration? _config;
    private DockerClient? _dockerClient;
    private DockerContainerRuntime? _sut;
    private bool _daemonReachable;

    private string HandOffVolume => $"foundry-test-handoff-{_testRun}";

    async ValueTask IAsyncLifetime.InitializeAsync()
    {
        _config = new DockerClientConfiguration();
        _dockerClient = _config.CreateClient();

        _daemonReachable = await ProbeDaemonAsync();
        if (!_daemonReachable)
        {
            return;
        }

        await PullImageIfAbsentAsync();
        _sut = new DockerContainerRuntime(_dockerClient.Containers, _dockerClient.Volumes, _dockerClient.Exec);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        if (_dockerClient is null)
        {
            return;
        }

        try
        {
            if (_daemonReachable)
            {
                await TryCleanupAsync(RemoveTestContainersAsync);
                await TryCleanupAsync(() => _dockerClient.Volumes.RemoveAsync(HandOffVolume, force: true, CancellationToken.None));
            }
        }
        finally
        {
            _dockerClient.Dispose();
            _config?.Dispose();
        }
    }

    [Fact]
    public async Task UnderThePublisherHardening_TheUploadedFileIsReadableAndTheContainerCanWriteBesideIt()
    {
        // Arrange
        Assert.SkipUnless(_daemonReachable, "Docker daemon is not reachable.");
        DockerContainerRuntime sut = _sut.ShouldNotBeNull();
        await _dockerClient!.Volumes.CreateAsync(
            new VolumesCreateParameters { Name = HandOffVolume, Labels = new Dictionary<string, string> { [TestLabelKey] = _testRun } },
            TestContext.Current.CancellationToken);
        WorkerContainerSpec spec = WorkerHardeningSpec.ApplyToPublisher(new(
            Image,
            new Dictionary<string, string>(),
            new Dictionary<string, string> { [TestLabelKey] = _testRun },
            ["/bin/sh", "-c", Probe])
        {
            User = $"{PublisherUid}:{PublisherUid}",
            MemoryLimitMb = 256,
            CpuLimit = 0.5,
            PidsLimit = 64,
            VolumeMounts = [new VolumeMount(HandOffVolume, WorkerVolumeNames.HandOffContainerPath)],
        });
        ContainerFile[] files =
        [
            new ContainerFile.Directory("/handoff/in", PublisherUid, PublisherUid, 0b111_101_101),
            new ContainerFile.Directory("/handoff/in/audit", PublisherUid, PublisherUid, 0b111_101_101),
            new ContainerFile.Regular("/handoff/in/audit/packet.json", new string('p', PacketBytes), PublisherUid, PublisherUid, 0b110_100_100),
        ];

        // Act
        string containerId = await sut.CreateAndStartAsync(
            DockerWorkerOrchestrator.ToCreateParameters(spec),
            TestContext.Current.CancellationToken,
            files);
        long exitCode = await sut.WaitAsync(containerId, TestContext.Current.CancellationToken);
        string log = await sut.GetAllLogsAsync(containerId, TestContext.Current.CancellationToken) ?? string.Empty;

        // Assert
        string[] lines = [.. log
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => DockerLogLine.StripTimestamp(l).Trim())];
        lines.ShouldSatisfyAllConditions(
            () => exitCode.ShouldBe(0, log),
            () => lines.ShouldContain($"bytes={PacketBytes}", log),
            () => lines.ShouldContain($"stat=/handoff/in:{PublisherUid}:{PublisherUid}:755", log),
            () => lines.ShouldContain($"stat=/handoff/in/audit:{PublisherUid}:{PublisherUid}:755", log),
            () => lines.ShouldContain($"stat=/handoff/in/audit/packet.json:{PublisherUid}:{PublisherUid}:644", log),
            () => lines.ShouldContain("wrote=source.bundle", log));
    }

    [Fact]
    public async Task AnEnvEntryOneByteOverMaxArgStrlen_IsRejectedAndCreatesNoContainer()
    {
        // Arrange
        Assert.SkipUnless(_daemonReachable, "Docker daemon is not reachable.");
        DockerContainerRuntime sut = _sut.ShouldNotBeNull();
        const string key = "AUDIT_PACKET";
        CreateContainerParameters createParams = new()
        {
            Image = Image,
            Cmd = ["true"],
            Env = [key + "=" + new string('x', IDockerContainerRuntime.MaxArgStringBytes - key.Length)],
            Labels = new Dictionary<string, string> { [TestLabelKey] = _testRun },
        };

        // Act
        DockerApiException thrown = await Should.ThrowAsync<DockerApiException>(
            () => sut.CreateAndStartAsync(createParams, TestContext.Current.CancellationToken));

        // Assert
        IList<ContainerListResponse> containers = await ListTestContainersAsync();
        thrown.ShouldSatisfyAllConditions(
            () => thrown.StatusCode.ShouldBe(HttpStatusCode.BadRequest),
            () => thrown.Message.ShouldContain(key),
            () => containers.ShouldBeEmpty());
    }

    private Task<IList<ContainerListResponse>> ListTestContainersAsync() =>
        _dockerClient!.Containers.ListContainersAsync(
            new ContainersListParameters
            {
                All = true,
                Filters = new Dictionary<string, IDictionary<string, bool>>
                {
                    ["label"] = new Dictionary<string, bool> { [$"{TestLabelKey}={_testRun}"] = true },
                },
            },
            CancellationToken.None);

    private async Task RemoveTestContainersAsync()
    {
        foreach (ContainerListResponse container in await ListTestContainersAsync())
        {
            await TryCleanupAsync(() => _dockerClient!.Containers.RemoveContainerAsync(
                container.ID,
                new ContainerRemoveParameters { Force = true, RemoveVolumes = true },
                CancellationToken.None));
        }
    }

    // Each step is guarded on its own so one failure cannot skip the remaining steps, and none can mask the test outcome.
    private static async Task TryCleanupAsync(Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (DockerApiException)
        {
            // Already removed or never created; nothing more to clean.
        }
        catch (HttpRequestException)
        {
            // Daemon went away mid-teardown.
        }
        catch (IOException)
        {
            // Pipe or socket to the daemon broke mid-teardown.
        }
        catch (TimeoutException)
        {
            // Daemon did not answer in time.
        }
        catch (OperationCanceledException)
        {
            // Request cancelled or timed out by the client.
        }
    }

    private async Task<bool> ProbeDaemonAsync()
    {
        try
        {
            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(3));
            await _dockerClient!.System.PingAsync(cts.Token);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (DockerApiException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task PullImageIfAbsentAsync()
    {
        try
        {
            await _dockerClient!.Images.InspectImageAsync(Image, TestContext.Current.CancellationToken);
            return;
        }
        catch (DockerImageNotFoundException)
        {
            // Not cached locally — pull below.
        }

        await _dockerClient!.Images.CreateImageAsync(
            new ImagesCreateParameters { FromImage = ImageRepository, Tag = ImageTag },
            authConfig: null,
            progress: new Progress<JSONMessage>(),
            cancellationToken: TestContext.Current.CancellationToken);
    }
}
