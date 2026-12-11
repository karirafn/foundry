using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Pipelines;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;

using Docker.DotNet;
using Docker.DotNet.Models;

namespace Foundry.Shared.Infrastructure.Docker;

internal sealed class DockerContainerRuntime(
    IContainerOperations containerOperations,
    IVolumeOperations volumeOperations,
    IExecOperations execOperations) : IDockerContainerRuntime
{
    // The Docker logs API's tail value for "no tail limit".
    private const string AllLines = "all";

    private const int ReadBufferSize = 81_920;

    public async Task<string> CreateAndStartAsync(
        CreateContainerParameters createParams,
        CancellationToken cancellationToken,
        IReadOnlyList<ContainerFile>? files = null)
    {
        ArgumentNullException.ThrowIfNull(createParams);
        EnsureArgStringsFit(createParams);

        CreateContainerResponse response = await containerOperations.CreateContainerAsync(
            createParams,
            cancellationToken);

        try
        {
            if (files is { Count: > 0 })
            {
                await UploadAsync(response.ID, files, cancellationToken);
            }

            await containerOperations.StartContainerAsync(
                response.ID,
                new ContainerStartParameters(),
                cancellationToken);
        }
        catch
        {
            await RemoveCreatedAsync(response.ID);
            throw;
        }

        return response.ID;
    }

    // Measured before Docker is called: an over-long string otherwise fails execve with E2BIG, which surfaces only as an
    // unexplained exit 255. The message names the entry and never its value, which may be a secret.
    private static void EnsureArgStringsFit(CreateContainerParameters createParams)
    {
        foreach (string entry in createParams.Env ?? [])
        {
            if (Encoding.UTF8.GetByteCount(entry) > IDockerContainerRuntime.MaxArgStringBytes)
            {
                int separator = entry.IndexOf('=', StringComparison.Ordinal);
                string key = separator < 0 ? entry[..Math.Min(entry.Length, 64)] : entry[..separator];
                throw OverLimit($"The environment variable {key}");
            }
        }

        EnsureArgvFits("Cmd", createParams.Cmd);
        EnsureArgvFits("Entrypoint", createParams.Entrypoint);
    }

    private static void EnsureArgvFits(string list, IList<string>? argv)
    {
        if (argv is null)
        {
            return;
        }

        for (int i = 0; i < argv.Count; i++)
        {
            if (Encoding.UTF8.GetByteCount(argv[i]) > IDockerContainerRuntime.MaxArgStringBytes)
            {
                throw OverLimit(string.Create(CultureInfo.InvariantCulture, $"The argument {list}[{i}]"));
            }
        }
    }

    private static DockerApiException OverLimit(string subject) =>
        new(
            HttpStatusCode.BadRequest,
            string.Create(
                CultureInfo.InvariantCulture,
                $"{subject} exceeds the {IDockerContainerRuntime.MaxArgStringBytes}-byte limit (MAX_ARG_STRLEN) a process accepts; pass it as a file instead."));

    private async Task UploadAsync(string containerId, IReadOnlyList<ContainerFile> files, CancellationToken cancellationToken)
    {
        string root = CommonParentDirectory(files);

        using MemoryStream archive = new();
        await using (TarWriter writer = new(archive, TarEntryFormat.Pax, leaveOpen: true))
        {
            // Shallower paths first, so each directory entry precedes the entries inside it.
            foreach (ContainerFile file in files.OrderBy(f => f.Path.Count(c => c == '/')))
            {
                await writer.WriteEntryAsync(ToTarEntry(file, root), cancellationToken);
            }
        }

        archive.Position = 0;
        await containerOperations.ExtractArchiveToContainerAsync(
            containerId,
            new ContainerPathStatParameters { Path = root, AllowOverwriteDirWithFile = false },
            archive,
            cancellationToken);
    }

    private static PaxTarEntry ToTarEntry(ContainerFile file, string root)
    {
        string name = root == "/" ? file.Path[1..] : file.Path[(root.Length + 1)..];

        PaxTarEntry entry = file switch
        {
            ContainerFile.Directory => new PaxTarEntry(TarEntryType.Directory, name + "/"),
            ContainerFile.Regular regular => new PaxTarEntry(TarEntryType.RegularFile, name)
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes(regular.Content)),
            },
            ContainerFile.Bytes binary => new PaxTarEntry(TarEntryType.RegularFile, name)
            {
                DataStream = new MemoryStream(binary.Content.ToArray()),
            },
            _ => throw new UnreachableException($"Unknown container file kind: {file.GetType().Name}"),
        };

        entry.Uid = file.Uid;
        entry.Gid = file.Gid;
        entry.Mode = (UnixFileMode)file.Mode;
        return entry;
    }

    // The deepest directory every entry's parent lies in; the archive is extracted there, so for files on a mounted
    // volume the target is that mount and the daemon accepts the upload under a read-only root filesystem.
    private static string CommonParentDirectory(IReadOnlyList<ContainerFile> files)
    {
        string[] common = ParentSegments(files[0].Path);
        foreach (ContainerFile file in files.Skip(1))
        {
            string[] segments = ParentSegments(file.Path);
            int shared = 0;
            while (shared < common.Length && shared < segments.Length
                   && string.Equals(common[shared], segments[shared], StringComparison.Ordinal))
            {
                shared++;
            }

            common = common[..shared];
        }

        return "/" + string.Join('/', common);
    }

    private static string[] ParentSegments(string path)
    {
        string[] segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments[..^1];
    }

    // The original failure is what the caller needs; the transient-container reaper is the backstop for a container
    // this removal leaves behind.
    private async Task RemoveCreatedAsync(string containerId)
    {
#pragma warning disable CA1031 // A failed cleanup must not mask the upload or start failure being rethrown.
        try
        {
            await RemoveAsync(containerId, CancellationToken.None);
        }
        catch (Exception)
        {
            // Swallowed: see above.
        }
#pragma warning restore CA1031
    }

    public async Task StopAsync(
        string containerId,
        int waitBeforeKillSeconds,
        CancellationToken cancellationToken)
    {
        try
        {
            await containerOperations.StopContainerAsync(
                containerId,
                new ContainerStopParameters { WaitBeforeKillSeconds = (uint)waitBeforeKillSeconds },
                cancellationToken);
        }
        catch (DockerContainerNotFoundException)
        {
            // Container already gone — treat as successful stop.
        }
    }

    public async Task RemoveAsync(
        string containerId,
        CancellationToken cancellationToken)
    {
        try
        {
            await containerOperations.RemoveContainerAsync(
                containerId,
                // RemoveVolumes deletes only the container's anonymous volumes (the worker's scratch
                // /workspace and /home/node); named volumes such as the credential store are never touched.
                new ContainerRemoveParameters { Force = true, RemoveVolumes = true },
                cancellationToken);
        }
        catch (DockerContainerNotFoundException)
        {
            // Container already gone — treat as successful removal.
        }
        catch (DockerApiException ex)
            when (ex.StatusCode == HttpStatusCode.Conflict
                  && ex.ResponseBody.Contains("already in progress", StringComparison.OrdinalIgnoreCase))
        {
            // AutoRemove raced our explicit call — container is being removed, which is the desired end state.
        }
    }

    public async Task<ContainerInspectResponse> InspectAsync(
        string containerId,
        CancellationToken cancellationToken)
    {
        return await containerOperations.InspectContainerAsync(
            containerId,
            cancellationToken);
    }

    public async Task<IList<ContainerListResponse>> ListAsync(
        ContainersListParameters parameters,
        CancellationToken cancellationToken)
    {
        return await containerOperations.ListContainersAsync(
            parameters,
            cancellationToken);
    }

    public async Task<long> WaitAsync(
        string containerId,
        CancellationToken cancellationToken)
    {
        ContainerWaitResponse response = await containerOperations.WaitContainerAsync(
            containerId,
            cancellationToken);

        return response.StatusCode;
    }

    public async IAsyncEnumerable<string> StreamLogsAsync(
        string containerId,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ContainerLogsParameters logsParams = new()
        {
            Follow = true,
            ShowStdout = true,
            ShowStderr = true,
            Timestamps = true,
        };

        using MultiplexedStream multiplexedStream = await containerOperations.GetContainerLogsAsync(
            containerId,
            false,
            logsParams,
            cancellationToken);

        Pipe pipe = new();

        using CancellationTokenSource pumpCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // Rebuilt lines are re-encoded into the pipe so the reader below still splits them as before.
        async ValueTask WriteLineAsync(string line)
        {
            await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(line), pumpCts.Token);
        }

        Task copyTask = Task.Run(
            async () =>
            {
                Exception? pumpFault = null;
                PartialLogMessageReassembler reassembler = new();
                try
                {
                    await ReadLinesAsync(multiplexedStream, reassembler, WriteLineAsync, pumpCts.Token);
                }
                catch (Exception ex) when (
                    ex is EndOfStreamException
                    || (ex is IOException ioEx
                        && ioEx.Message.Contains("Unexpected end of stream", StringComparison.Ordinal)))
                {
                    // The Docker log stream terminates when the container exits.
                    foreach (string line in reassembler.Complete())
                    {
                        await WriteLineAsync(line);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Unexpected pump fault — record it so CompleteAsync forwards it to the pipe reader.
                    pumpFault = ex;
                }
                finally
                {
                    await pipe.Writer.CompleteAsync(pumpFault);
                }
            },
            pumpCts.Token);

        using StreamReader reader = new(pipe.Reader.AsStream());

        try
        {
            string? line;
            while ((line = await ReadLineOrEndAsync(reader, cancellationToken)) is not null)
            {
                yield return line;
            }
        }
        finally
        {
#pragma warning disable CA1031 // Intentional catch-all in teardown: copyTask is a background pump being shut down; any exception here is irrelevant to the consumer
            await pumpCts.CancelAsync();
            try
            {
                await copyTask;
            }
            catch (OperationCanceledException)
            {
                // Expected: pumpCts was just cancelled above, so an OCE from the pump is a normal teardown signal.
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Swallow — residual pump exception during teardown; irrelevant to the consumer.
            }
#pragma warning restore CA1031
        }
    }

    public Task<string?> GetLogsAsync(
        string containerId,
        int tailLines,
        CancellationToken cancellationToken)
    {
        return ReadLogsAsync(containerId, tailLines.ToString(CultureInfo.InvariantCulture), cancellationToken);
    }

    public Task<string?> GetAllLogsAsync(
        string containerId,
        CancellationToken cancellationToken)
    {
        return ReadLogsAsync(containerId, AllLines, cancellationToken);
    }

    private async Task<string?> ReadLogsAsync(
        string containerId,
        string tail,
        CancellationToken cancellationToken)
    {
        ContainerLogsParameters logsParams = new()
        {
            Follow = false,
            ShowStdout = true,
            ShowStderr = true,
            Timestamps = true,
            Tail = tail,
        };

        try
        {
            using MultiplexedStream multiplexedStream = await containerOperations.GetContainerLogsAsync(
                containerId,
                false,
                logsParams,
                cancellationToken);

            StringBuilder log = new();
            await ReadLinesAsync(
                multiplexedStream,
                new PartialLogMessageReassembler(),
                line =>
                {
                    log.Append(line);
                    return ValueTask.CompletedTask;
                },
                cancellationToken);

            return log.ToString();
        }
        catch (DockerContainerNotFoundException)
        {
            // Container already gone — no logs to return.
            return null;
        }
    }

    public async Task CreateVolumeAsync(
        VolumesCreateParameters parameters,
        CancellationToken cancellationToken)
    {
        await volumeOperations.CreateAsync(
            parameters,
            cancellationToken);
    }

    public async Task RemoveVolumeAsync(
        string name,
        bool force,
        CancellationToken cancellationToken)
    {
        try
        {
            await volumeOperations.RemoveAsync(name, force, cancellationToken);
        }
        catch (DockerApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // Volume already gone — treat as successful removal.
        }
    }

    public async Task<IReadOnlyList<(string Name, IReadOnlyDictionary<string, string> Labels)>> ListVolumesByLabelAsync(
        string labelKey,
        CancellationToken cancellationToken)
    {
        VolumesListParameters parameters = new()
        {
            Filters = new Dictionary<string, IDictionary<string, bool>>
            {
                ["label"] = new Dictionary<string, bool> { [labelKey] = true },
            },
        };

        VolumesListResponse response = await volumeOperations.ListAsync(parameters, cancellationToken);

        return (response.Volumes ?? [])
            .Select(v => (v.Name, (IReadOnlyDictionary<string, string>)(v.Labels ?? new Dictionary<string, string>())))
            .ToList();
    }

    public async Task<string> ExecCaptureStdoutAsync(
        string containerId,
        IReadOnlyList<string> command,
        IReadOnlyList<string> environment,
        int? maxBytes,
        CancellationToken cancellationToken)
    {
        ContainerExecCreateParameters execParams = new()
        {
            Cmd = [.. command],
            AttachStdin = false,
            AttachStdout = true,
            AttachStderr = false,
        };

        if (environment.Count > 0)
        {
            execParams.Env = [.. environment];
        }

        ContainerExecCreateResponse execResponse = await execOperations.ExecCreateContainerAsync(
            containerId,
            execParams,
            cancellationToken);

        using MultiplexedStream stream = await execOperations.StartAndAttachContainerExecAsync(
            execResponse.ID,
            false,
            cancellationToken);

        using MemoryStream stdoutStream = new();
        await stream.CopyOutputToAsync(Stream.Null, stdoutStream, Stream.Null, cancellationToken);

        stdoutStream.Seek(0, SeekOrigin.Begin);
        using StreamReader reader = new(stdoutStream, Encoding.UTF8);

        if (maxBytes is null)
        {
            return await reader.ReadToEndAsync(cancellationToken);
        }

        char[] buffer = new char[maxBytes.Value];
        int charsRead = await reader.ReadAsync(buffer, cancellationToken);
        return new string(buffer, 0, charsRead);
    }

    public async Task<string?> ReadFileAsync(
        string containerId,
        string filePath,
        CancellationToken cancellationToken)
    {
        string content = await ExecCaptureStdoutAsync(
            containerId,
            ["cat", filePath],
            [],
            maxBytes: null,
            cancellationToken);

        return string.IsNullOrWhiteSpace(content) ? null : content;
    }

    public async Task WriteFileAsync(
        string containerId,
        string filePath,
        string content,
        CancellationToken cancellationToken)
    {
        // Pass content via env J and path via env P — neither is interpolated — to avoid shell injection.
        ContainerExecCreateResponse execResponse = await execOperations.ExecCreateContainerAsync(
            containerId,
            new ContainerExecCreateParameters
            {
                Cmd = ["sh", "-c", "printf '%s' \"$J\" > \"$P\""],
                Env = [$"J={content}", $"P={filePath}"],
                AttachStdout = false,
                AttachStderr = false,
            },
            cancellationToken);

        using MultiplexedStream stream = await execOperations.StartAndAttachContainerExecAsync(
            execResponse.ID,
            false,
            cancellationToken);

        await stream.CopyOutputToAsync(Stream.Null, Stream.Null, Stream.Null, cancellationToken);
    }

    public async Task ExecAsync(
        string containerId,
        IReadOnlyList<string> command,
        IReadOnlyList<string> environment,
        CancellationToken cancellationToken)
    {
        ContainerExecCreateParameters execParams = new()
        {
            Cmd = [.. command],
            Env = [.. environment],
            AttachStdin = false,
            AttachStdout = true,
            AttachStderr = true,
        };

        ContainerExecCreateResponse execResponse = await execOperations.ExecCreateContainerAsync(
            containerId,
            execParams,
            cancellationToken);

        using MultiplexedStream stream = await execOperations.StartAndAttachContainerExecAsync(
            execResponse.ID,
            false,
            cancellationToken);

        await stream.CopyOutputToAsync(Stream.Null, Stream.Null, Stream.Null, cancellationToken);
    }


    // Reads each output stream's bytes separately (ReadOutputAsync reports which stream every read came
    // from), so the reassembler can rejoin partial log messages per stream.
    private static async Task ReadLinesAsync(
        MultiplexedStream multiplexedStream,
        PartialLogMessageReassembler reassembler,
        Func<string, ValueTask> onLine,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[ReadBufferSize];
        while (true)
        {
            MultiplexedStream.ReadResult read = await multiplexedStream.ReadOutputAsync(
                buffer,
                0,
                buffer.Length,
                cancellationToken);

            if (read.EOF)
            {
                break;
            }

            foreach (string line in reassembler.Append(read.Target, buffer.AsSpan(0, read.Count)))
            {
                await onLine(line);
            }
        }

        foreach (string line in reassembler.Complete())
        {
            await onLine(line);
        }
    }
    /// <summary>
    /// Reads the next line from <paramref name="reader"/>, passing <paramref name="cancellationToken"/>
    /// for prompt cancellation. When the consumer cancels (OperationCanceledException), returns
    /// <see langword="null"/> so the read loop can exit as a clean <c>yield break</c> rather than
    /// letting the OCE escape the async iterator.
    /// </summary>
    /// <remarks>
    /// The catch lives here because <c>yield return</c> cannot appear inside a <c>try/catch</c> block.
    /// </remarks>
    private static async Task<string?> ReadLineOrEndAsync(
        StreamReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            return await reader.ReadLineAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Consumer cancelled — signal end-of-stream rather than propagating the OCE.
            return null;
        }
    }
}
