using System.Text;

using Docker.DotNet;
using Docker.DotNet.Models;

using Foundry.Shared.Infrastructure.Docker;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Workers.Infrastructure.DockerWorkerOrchestratorTests;

/// <summary>
/// Proves against a live Docker daemon that a stdout line longer than Docker's 16 KiB log buffer, which
/// Docker splits into partial log messages, comes back whole from every log read, with a 2-byte character
/// across the first boundary intact and a stderr line written in the middle of it kept separate.
/// These tests skip cleanly when no daemon is reachable.
/// </summary>
public sealed class WhenContainerEmitsLineSplitIntoPartialLogMessages : IAsyncLifetime
{
    private const string Image = "busybox:latest";
    private const string StderrLine = "stderr line between partial messages";
    private const int LeadingBytes = 16_383;
    private const int LineBytes = 40_000;
    private const int FirstWriteBytes = 20_000;

    // 'é' occupies bytes 16,383 and 16,384 of the line, straddling Docker's 16 KiB partial-message boundary.
    private static readonly string StdoutLine =
        new string('a', LeadingBytes) + "é" + new string('b', LineBytes - LeadingBytes - 2);

    private DockerClientConfiguration? _config;
    private DockerClient? _dockerClient;
    private string? _containerId;
    private DockerContainerRuntime? _sut;
    private bool _daemonReachable;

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

        int firstTrailingBytes = FirstWriteBytes - LeadingBytes - 2;
        int secondTrailingBytes = LineBytes - FirstWriteBytes;
        string cmd =
            $"head -c {LeadingBytes} /dev/zero | tr '\\000' a; printf '\\303\\251'; "
            + $"head -c {firstTrailingBytes} /dev/zero | tr '\\000' b; "
            + "sleep 1; "
            + $"echo '{StderrLine}' >&2; "
            + "sleep 1; "
            + $"head -c {secondTrailingBytes} /dev/zero | tr '\\000' b; echo";

        CreateContainerResponse response = await _dockerClient.Containers.CreateContainerAsync(
            new CreateContainerParameters
            {
                Image = Image,
                Name = $"foundry-integration-test-{Guid.NewGuid():N}",
                Cmd = ["/bin/sh", "-c", cmd],
                Tty = false,
                AttachStdout = true,
                AttachStderr = true,

                // The json-file driver stores each partial message as a JSON string, replacing half a UTF-8
                // character with U+FFFD before any reader sees it; the local driver keeps the raw bytes.
                HostConfig = new HostConfig { LogConfig = new LogConfig { Type = "local" } },
            },
            TestContext.Current.CancellationToken);

        _containerId = response.ID;

        await _dockerClient.Containers.StartContainerAsync(
            _containerId,
            new ContainerStartParameters(),
            TestContext.Current.CancellationToken);

        await _dockerClient.Containers.WaitContainerAsync(
            _containerId,
            TestContext.Current.CancellationToken);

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
            if (_containerId is not null)
            {
                try
                {
                    await _dockerClient.Containers.RemoveContainerAsync(
                        _containerId,
                        new ContainerRemoveParameters { Force = true },
                        CancellationToken.None);
                }
                catch (DockerContainerNotFoundException)
                {
                    // Already removed — nothing to do.
                }
            }
        }
        finally
        {
            _dockerClient.Dispose();
            _config?.Dispose();
        }
    }

    [Fact]
    public async Task GetLogsAsync_ReturnsTheStdoutLineByteExactAndTheStderrLine()
    {
        // Arrange
        Assert.SkipUnless(_daemonReachable, "Docker daemon is not reachable.");
        DockerContainerRuntime sut = _sut.ShouldNotBeNull();

        // Act
        string? log = await sut.GetLogsAsync(_containerId.ShouldNotBeNull(), 100, TestContext.Current.CancellationToken);

        // Assert
        AssertLines(log.ShouldNotBeNull().Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task GetAllLogsAsync_ReturnsTheStdoutLineByteExactAndTheStderrLine()
    {
        // Arrange
        Assert.SkipUnless(_daemonReachable, "Docker daemon is not reachable.");
        DockerContainerRuntime sut = _sut.ShouldNotBeNull();

        // Act
        string? log = await sut.GetAllLogsAsync(_containerId.ShouldNotBeNull(), TestContext.Current.CancellationToken);

        // Assert
        AssertLines(log.ShouldNotBeNull().Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task StreamLogsAsync_YieldsTheStdoutLineByteExactAndTheStderrLine()
    {
        // Arrange
        Assert.SkipUnless(_daemonReachable, "Docker daemon is not reachable.");
        DockerContainerRuntime sut = _sut.ShouldNotBeNull();
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(30));

        // Act
        List<string> lines = [];
        await foreach (string line in sut.StreamLogsAsync(_containerId.ShouldNotBeNull(), cts.Token))
        {
            lines.Add(line);
        }

        // Assert
        AssertLines(lines);
    }

    private static void AssertLines(IReadOnlyCollection<string> lines)
    {
        List<(string Prefix, string Body)> split = [.. lines.Select(DockerLogLine.Split)];

        split.ShouldSatisfyAllConditions(
            () => split.Count.ShouldBe(2),
            () => split.ShouldAllBe(line => line.Prefix.Length > 0),
            () => split.Select(line => line.Body).ShouldContain(StderrLine),
            () => Encoding.UTF8.GetBytes(split.Single(line => line.Body != StderrLine).Body)
                .ShouldBe(Encoding.UTF8.GetBytes(StdoutLine)));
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
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task PullImageIfAbsentAsync()
    {
        await _dockerClient!.Images.CreateImageAsync(
            new ImagesCreateParameters
            {
                FromImage = "busybox",
                Tag = "latest",
            },
            authConfig: null,
            progress: new Progress<JSONMessage>(),
            cancellationToken: TestContext.Current.CancellationToken);
    }
}
