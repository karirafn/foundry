using System.Runtime.CompilerServices;

using Docker.DotNet;
using Docker.DotNet.Models;

using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.UnitTests.Fakes.Workers;

/// <summary>
/// Scriptable in-memory fake of <see cref="IDockerContainerRuntime"/> for unit-testing
/// orchestrator behavior without a real Docker daemon.
/// <para>
/// Script return values and exceptions via the <c>With*</c> fluent methods.
/// Capture call arguments via <c>Last*</c> and <c>All*</c> properties.
/// </para>
/// </summary>
internal sealed class FakeDockerContainerRuntime : IDockerContainerRuntime
{
    private string _createAndStartContainerId = "fake-container-id";
    private Exception? _createAndStartException;
    private ContainerInspectResponse? _inspectResponse;
    private Exception? _inspectException;
    private Exception? _removeVolumeException;
    private IList<ContainerListResponse> _listResponse = [];
    private IReadOnlyList<(string Name, IReadOnlyDictionary<string, string> Labels)> _volumeListResponse = [];
    private string? _getLogsResult;
    private string? _getAllLogsResult;
    private Func<CancellationToken, string?>? _getAllLogs;
    private string _execCaptureStdout = "";
    private string? _readFileResult;
    private Queue<string?>? _readFileResults;
    private readonly List<string> _callLog = [];
    private string[] _streamLogLines = [];
    private readonly List<string> _allRemovedVolumeNames = [];
    private long _waitExitCode;
    private bool _waitBlocksUntilCancelled;

    // Captured call arguments
    public CreateContainerParameters? LastCreateAndStartParameters { get; private set; }
    public IReadOnlyList<ContainerFile>? LastCreateAndStartFiles { get; private set; }

    public string? LastStopContainerId { get; private set; }
    public int LastStopWaitBeforeKillSeconds { get; private set; }
    public string? LastRemoveContainerId { get; private set; }
    public string? LastInspectContainerId { get; private set; }
    public string? LastRemovedVolumeName { get; private set; }
    public IReadOnlyList<string> AllRemovedVolumeNames => _allRemovedVolumeNames;
    public ContainersListParameters? LastListParameters { get; private set; }
    public VolumesCreateParameters? LastCreateVolumeParameters { get; private set; }
    public string? LastExecContainerId { get; private set; }
    public IReadOnlyList<string>? LastExecCommand { get; private set; }
    public IReadOnlyList<string>? LastExecEnvironment { get; private set; }
    public int? LastExecMaxBytes { get; private set; }
    public string? LastReadFilePath { get; private set; }

    /// <summary>
    /// Ordered log of exec, read, wait, stop and remove calls: <c>exec:&lt;argv&gt;</c>, <c>read:&lt;path&gt;</c>, <c>wait:&lt;id&gt;</c>,
    /// <c>stop:&lt;id&gt;</c>, <c>remove:&lt;id&gt;</c>.
    /// </summary>
    public IReadOnlyList<string> CallLog => _callLog;
    public string? LastWriteFilePath { get; private set; }
    public string? LastWriteFileContent { get; private set; }
    public string? LastExecAsyncContainerId { get; private set; }
    public IReadOnlyList<string>? LastExecAsyncCommand { get; private set; }
    public IReadOnlyList<string>? LastExecAsyncEnvironment { get; private set; }
    public string? LastStreamLogsContainerId { get; private set; }
    public string? LastGetLogsContainerId { get; private set; }
    public int LastGetLogsTailLines { get; private set; }
    public string? LastGetAllLogsContainerId { get; private set; }
    public string? LastWaitContainerId { get; private set; }

    // ── Scripting fluent API ──────────────────────────────────────────────────

    public FakeDockerContainerRuntime WithContainerId(string containerId)
    {
        _createAndStartContainerId = containerId;
        return this;
    }

    public FakeDockerContainerRuntime WithRemoveVolumeThrowing(Exception exception)
    {
        _removeVolumeException = exception;
        return this;
    }

    public FakeDockerContainerRuntime WithCreateAndStartThrowing(Exception exception)
    {
        _createAndStartException = exception;
        return this;
    }

    public FakeDockerContainerRuntime WithInspectResponse(ContainerInspectResponse response)
    {
        _inspectResponse = response;
        return this;
    }

    public FakeDockerContainerRuntime WithInspectThrowing(Exception exception)
    {
        _inspectException = exception;
        return this;
    }

    public FakeDockerContainerRuntime WithInspectWorkerRunId(string workerRunId)
    {
        _inspectResponse = new ContainerInspectResponse
        {
            State = new ContainerState { Running = false },
            Config = new Config
            {
                Labels = new Dictionary<string, string>
                {
                    ["foundry.worker-run-id"] = workerRunId,
                },
            },
        };
        return this;
    }

    public FakeDockerContainerRuntime WithWaitExitCode(long exitCode)
    {
        _waitExitCode = exitCode;
        return this;
    }

    public FakeDockerContainerRuntime WithWaitBlockingUntilCancelled()
    {
        _waitBlocksUntilCancelled = true;
        return this;
    }

    public FakeDockerContainerRuntime WithListResponse(IList<ContainerListResponse> response)
    {
        _listResponse = response;
        return this;
    }

    public FakeDockerContainerRuntime WithGetLogsResult(string? result)
    {
        _getLogsResult = result;
        return this;
    }

    public FakeDockerContainerRuntime WithGetAllLogsResult(string? result)
    {
        _getAllLogsResult = result;
        return this;
    }

    /// <summary>Reads all logs through <paramref name="read"/>, which may throw or cancel, instead of a fixed result.</summary>
    public FakeDockerContainerRuntime WithGetAllLogs(Func<CancellationToken, string?> read)
    {
        _getAllLogs = read;
        return this;
    }

    public FakeDockerContainerRuntime WithExecCaptureStdout(string stdout)
    {
        _execCaptureStdout = stdout;
        return this;
    }

    public FakeDockerContainerRuntime WithReadFileResult(string? result)
    {
        _readFileResult = result;
        return this;
    }

    /// <summary>
    /// Scripts successive <see cref="ReadFileAsync"/> results; once exhausted, the last one repeats.
    /// </summary>
    public FakeDockerContainerRuntime WithReadFileResults(params string?[] results)
    {
        _readFileResults = new Queue<string?>(results);
        return this;
    }

    public FakeDockerContainerRuntime WithStreamLogLines(params string[] lines)
    {
        _streamLogLines = lines;
        return this;
    }

    public FakeDockerContainerRuntime WithVolumeListResponse(
        IReadOnlyList<(string Name, IReadOnlyDictionary<string, string> Labels)> response)
    {
        _volumeListResponse = response;
        return this;
    }

    // ── IDockerContainerRuntime implementation ────────────────────────────────

    public Task<string> CreateAndStartAsync(
        CreateContainerParameters createParams,
        CancellationToken cancellationToken,
        IReadOnlyList<ContainerFile>? files = null)
    {
        LastCreateAndStartParameters = createParams;
        LastCreateAndStartFiles = files;

        if (_createAndStartException is not null)
        {
            return Task.FromException<string>(_createAndStartException);
        }

        return Task.FromResult(_createAndStartContainerId);
    }

    public Task StopAsync(
        string containerId,
        int waitBeforeKillSeconds,
        CancellationToken cancellationToken)
    {
        LastStopContainerId = containerId;
        LastStopWaitBeforeKillSeconds = waitBeforeKillSeconds;
        _callLog.Add($"stop:{containerId}");
        return Task.CompletedTask;
    }

    public Task RemoveAsync(
        string containerId,
        CancellationToken cancellationToken)
    {
        LastRemoveContainerId = containerId;
        _callLog.Add($"remove:{containerId}");
        return Task.CompletedTask;
    }

    public Task<ContainerInspectResponse> InspectAsync(
        string containerId,
        CancellationToken cancellationToken)
    {
        LastInspectContainerId = containerId;

        if (_inspectException is not null)
        {
            return Task.FromException<ContainerInspectResponse>(_inspectException);
        }

        return Task.FromResult(_inspectResponse ?? new ContainerInspectResponse
        {
            State = new ContainerState { Running = true },
        });
    }

    public Task<IList<ContainerListResponse>> ListAsync(
        ContainersListParameters parameters,
        CancellationToken cancellationToken)
    {
        LastListParameters = parameters;
        return Task.FromResult(_listResponse);
    }

    public Task<long> WaitAsync(
        string containerId,
        CancellationToken cancellationToken)
    {
        LastWaitContainerId = containerId;
        _callLog.Add($"wait:{containerId}");

        if (_waitBlocksUntilCancelled)
        {
            return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ContinueWith(
                _ => _waitExitCode,
                cancellationToken,
                TaskContinuationOptions.OnlyOnRanToCompletion,
                TaskScheduler.Default);
        }

        return Task.FromResult(_waitExitCode);
    }

    public async IAsyncEnumerable<string> StreamLogsAsync(
        string containerId,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        LastStreamLogsContainerId = containerId;
        foreach (string line in _streamLogLines)
        {
            yield return line;
            await Task.Yield();
        }
    }

    public Task<string?> GetLogsAsync(
        string containerId,
        int tailLines,
        CancellationToken cancellationToken)
    {
        LastGetLogsContainerId = containerId;
        LastGetLogsTailLines = tailLines;
        return Task.FromResult(_getLogsResult);
    }

    public Task<string?> GetAllLogsAsync(
        string containerId,
        CancellationToken cancellationToken)
    {
        LastGetAllLogsContainerId = containerId;
        if (_getAllLogs is not null)
        {
            return Task.Run(() => _getAllLogs(cancellationToken), CancellationToken.None);
        }

        return Task.FromResult(_getAllLogsResult);
    }

    public Task CreateVolumeAsync(
        VolumesCreateParameters parameters,
        CancellationToken cancellationToken)
    {
        LastCreateVolumeParameters = parameters;
        return Task.CompletedTask;
    }

    public Task RemoveVolumeAsync(
        string name,
        bool force,
        CancellationToken cancellationToken)
    {
        if (_removeVolumeException is not null)
        {
            return Task.FromException(_removeVolumeException);
        }

        LastRemovedVolumeName = name;
        _allRemovedVolumeNames.Add(name);
        return Task.CompletedTask;
    }

    public string? LastListVolumesByLabelKey { get; private set; }

    public Task<IReadOnlyList<(string Name, IReadOnlyDictionary<string, string> Labels)>> ListVolumesByLabelAsync(
        string labelKey,
        CancellationToken cancellationToken)
    {
        LastListVolumesByLabelKey = labelKey;
        return Task.FromResult(_volumeListResponse);
    }

    public Task<string> ExecCaptureStdoutAsync(
        string containerId,
        IReadOnlyList<string> command,
        IReadOnlyList<string> environment,
        int? maxBytes,
        CancellationToken cancellationToken)
    {
        LastExecContainerId = containerId;
        LastExecCommand = command;
        LastExecEnvironment = environment;
        LastExecMaxBytes = maxBytes;
        _callLog.Add($"exec:{string.Join(' ', command)}");

        string result = maxBytes is null
            ? _execCaptureStdout
            : _execCaptureStdout.Length > maxBytes.Value
                ? _execCaptureStdout[..maxBytes.Value]
                : _execCaptureStdout;

        return Task.FromResult(result);
    }

    public Task<string?> ReadFileAsync(
        string containerId,
        string filePath,
        CancellationToken cancellationToken)
    {
        LastReadFilePath = filePath;
        _callLog.Add($"read:{filePath}");

        if (_readFileResults is { Count: > 0 })
        {
            _readFileResult = _readFileResults.Dequeue();
        }

        return Task.FromResult(_readFileResult);
    }

    public Task WriteFileAsync(
        string containerId,
        string filePath,
        string content,
        CancellationToken cancellationToken)
    {
        LastWriteFilePath = filePath;
        LastWriteFileContent = content;
        return Task.CompletedTask;
    }

    public Task ExecAsync(
        string containerId,
        IReadOnlyList<string> command,
        IReadOnlyList<string> environment,
        CancellationToken cancellationToken)
    {
        LastExecAsyncContainerId = containerId;
        LastExecAsyncCommand = command;
        LastExecAsyncEnvironment = environment;
        return Task.CompletedTask;
    }
}
