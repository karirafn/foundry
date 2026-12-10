using Docker.DotNet.Models;

namespace Foundry.Shared.Infrastructure.Docker;

public interface IDockerContainerRuntime
{
    /// <summary>
    /// Linux's <c>MAX_ARG_STRLEN</c>: <c>execve</c> refuses any single argv or env string longer than this many bytes,
    /// which Docker reports as exit 255 before the entrypoint runs.
    /// </summary>
    public const int MaxArgStringBytes = 131_071;

    // Container lifecycle

    /// <summary>
    /// Creates the container, uploads <paramref name="files"/> into it as one tar, and only then starts it; a container
    /// whose upload or start fails is removed before the error propagates. Throws <see cref="Docker.DotNet.DockerApiException"/>
    /// with <see cref="System.Net.HttpStatusCode.BadRequest"/>, before calling Docker, when an env entry or a
    /// <c>Cmd</c> or <c>Entrypoint</c> item exceeds <see cref="MaxArgStringBytes"/> UTF-8 bytes.
    /// </summary>
    Task<string> CreateAndStartAsync(
        CreateContainerParameters createParams,
        CancellationToken cancellationToken,
        IReadOnlyList<ContainerFile>? files = null);

    Task StopAsync(
        string containerId,
        int waitBeforeKillSeconds,
        CancellationToken cancellationToken);

    Task RemoveAsync(
        string containerId,
        CancellationToken cancellationToken);

    Task<ContainerInspectResponse> InspectAsync(
        string containerId,
        CancellationToken cancellationToken);

    Task<IList<ContainerListResponse>> ListAsync(
        ContainersListParameters parameters,
        CancellationToken cancellationToken);

    /// <summary>Waits until the container stops and returns its exit code.</summary>
    Task<long> WaitAsync(
        string containerId,
        CancellationToken cancellationToken);

    // Logs
    IAsyncEnumerable<string> StreamLogsAsync(
        string containerId,
        CancellationToken cancellationToken);

    Task<string?> GetLogsAsync(
        string containerId,
        int tailLines,
        CancellationToken cancellationToken);

    /// <summary>Reads the container's whole log, not limited to a tail; <c>null</c> when the container is gone.</summary>
    Task<string?> GetAllLogsAsync(
        string containerId,
        CancellationToken cancellationToken);

    // Volumes
    Task CreateVolumeAsync(
        VolumesCreateParameters parameters,
        CancellationToken cancellationToken);

    Task RemoveVolumeAsync(
        string name,
        bool force,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<(string Name, IReadOnlyDictionary<string, string> Labels)>> ListVolumesByLabelAsync(
        string labelKey,
        CancellationToken cancellationToken);

    // Exec / file I/O
    Task<string> ExecCaptureStdoutAsync(
        string containerId,
        IReadOnlyList<string> command,
        IReadOnlyList<string> environment,
        int? maxBytes,
        CancellationToken cancellationToken);

    Task<string?> ReadFileAsync(
        string containerId,
        string filePath,
        CancellationToken cancellationToken);

    Task WriteFileAsync(
        string containerId,
        string filePath,
        string content,
        CancellationToken cancellationToken);

    /// <summary>
    /// Execs a command with stdout and stderr attached (both discarded). Use for fire-and-wait
    /// exec calls that need output channels open but do not read them — e.g. delivering a login
    /// code via an environment variable.
    /// </summary>
    Task ExecAsync(
        string containerId,
        IReadOnlyList<string> command,
        IReadOnlyList<string> environment,
        CancellationToken cancellationToken);
}
