using System.Runtime.CompilerServices;

using Docker.DotNet;
using Docker.DotNet.Models;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.Modules.Workers.Infrastructure;

internal sealed class DockerWorkerOrchestrator(IDockerContainerRuntime runtime) : IWorkerOrchestrator
{
    private const string WorkerRunLabelKey = "foundry.worker-run-id";
    private const string ManagedLabelKey = "foundry.managed";
    private const long BytesPerMegabyte = 1024L * 1024L;
    private const long NanoCpusPerCpu = 1_000_000_000L;
    private const int DockerErrorMessageMaxLength = 500;
    private const int ContainerOutputMaxBytes = 65_536;

    /// <summary>
    /// How long a stopped worker gets between SIGTERM and SIGKILL. The entrypoint uses it to stop claude, commit the
    /// uncommitted work and write the Run bundle (ADR 0100), so it must outlast a large repository's sweep and bundle,
    /// yet stay under the Docker client's 100-second request timeout.
    /// </summary>
    internal const int WorkerStopGracePeriodSeconds = 90;

    internal static DeviceMapping MapDevice(string devicePath) =>
        new()
        {
            PathOnHost = devicePath,
            PathInContainer = devicePath,
            CgroupPermissions = "rwm",
        };

    internal static Mount MapVolumeMount(VolumeMount mount) =>
        new()
        {
            Type = "volume",
            Source = mount.VolumeName,
            Target = mount.ContainerPath,
            ReadOnly = mount.ReadOnly,
        };

    // No Source makes Docker create an anonymous volume, which the container removal deletes with it.
    private static Mount MapScratchVolume(string containerPath) =>
        new()
        {
            Type = "volume",
            Target = containerPath,
        };

    private static List<Mount>? MapMounts(WorkerContainerSpec spec)
    {
        List<Mount> mounts =
        [
            .. spec.ScratchVolumePaths.Select(MapScratchVolume),
            .. spec.VolumeMounts.Select(MapVolumeMount),
        ];
        return mounts.Count > 0 ? mounts : null;
    }

    /// <summary>The Engine API create request for a spec; shared by worker and Publisher containers.</summary>
    internal static CreateContainerParameters ToCreateParameters(WorkerContainerSpec spec) =>
        new()
        {
            Image = spec.Image,
            Cmd = [.. spec.Command],
            Entrypoint = spec.Entrypoint is null ? null : [.. spec.Entrypoint],
            User = spec.User,
            Env = [.. spec.EnvironmentVariables.Select(kv => $"{kv.Key}={kv.Value}")],
            Labels = new Dictionary<string, string>(spec.Labels),
            HostConfig = new HostConfig
            {
                Memory = spec.MemoryLimitMb * BytesPerMegabyte,
                NanoCPUs = (long)(spec.CpuLimit * NanoCpusPerCpu),
                PidsLimit = spec.PidsLimit,
                SecurityOpt = spec.SecurityOptions.Count > 0
                    ? [.. spec.SecurityOptions]
                    : null,
                Devices = spec.Devices.Count > 0
                    ? [.. spec.Devices.Select(MapDevice)]
                    : null,
                Mounts = MapMounts(spec),
                ExtraHosts = spec.ExtraHosts.Count > 0
                    ? [.. spec.ExtraHosts]
                    : null,
                Tmpfs = spec.TmpfsMounts.Count > 0
                    ? new Dictionary<string, string>(spec.TmpfsMounts)
                    : null,
                ReadonlyRootfs = spec.ReadOnlyRootFilesystem,
                CapDrop = spec.DroppedCapabilities.Count > 0
                    ? [.. spec.DroppedCapabilities]
                    : null,
                CapAdd = spec.Capabilities.Count > 0
                    ? [.. spec.Capabilities]
                    : null,
                // An empty list turns off the daemon's default /proc masking while null keeps it,
                // so the two must never collapse into one another.
                MaskedPaths = spec.UnmaskSystemPaths ? [] : null,
                ReadonlyPaths = spec.UnmaskSystemPaths ? [] : null,
            },
        };

    /// <summary>A Docker error message fit for a failure reason: secrets redacted, length capped.</summary>
    internal static string RedactDockerError(string message)
    {
        string redacted = SecretRedactor.Redact(message);
        return redacted.Length > DockerErrorMessageMaxLength
            ? redacted[..DockerErrorMessageMaxLength]
            : redacted;
    }

    public async Task EnsureCredentialVolumeAsync(CancellationToken cancellationToken)
    {
        await runtime.CreateVolumeAsync(
            new VolumesCreateParameters
            {
                Name = CredentialVolume.VolumeName,
                Labels = new Dictionary<string, string>
                {
                    [ManagedLabelKey] = "true",
                },
            },
            cancellationToken);
    }

    private async Task EnsureDataRootVolumeAsync(
        WorkerContainerSpec spec,
        CancellationToken cancellationToken)
    {
        // Name-prefix detection is safe here as a quick guard for the common case where no
        // data-root mount is present. The authoritative ownership marker for orphan reaping is
        // the "foundry.worker-run-id" label — WorkerRunStart.ApplyRootlessDinD is the
        // only producer of a data-root mount, so prefix-matching is a sound, low-cost filter.
        VolumeMount? dataRootMount = spec.VolumeMounts
            .FirstOrDefault(m => m.VolumeName.StartsWith(
                WorkerVolumeNames.DataRootVolumeNamePrefix,
                StringComparison.Ordinal));

        if (dataRootMount is null)
        {
            return;
        }

        if (!spec.Labels.TryGetValue(WorkerRunLabelKey, out string? runIdLabel))
        {
            return;
        }

        await runtime.CreateVolumeAsync(
            new VolumesCreateParameters
            {
                Name = dataRootMount.VolumeName,
                Labels = new Dictionary<string, string>
                {
                    [ManagedLabelKey] = "true",
                    [WorkerRunLabelKey] = runIdLabel,
                },
            },
            cancellationToken);
    }

    public async Task<Result<ContainerId>> StartAsync(
        WorkerContainerSpec spec,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureDataRootVolumeAsync(spec, cancellationToken);

            string containerId = await runtime.CreateAndStartAsync(ToCreateParameters(spec), cancellationToken, spec.Files);
            return Result<ContainerId>.Ok(ContainerId.From(containerId));
        }
        catch (DockerApiException ex)
        {
            // EnsureDataRootVolumeAsync ran before CreateAndStartAsync, so a start failure
            // leaves the data-root volume orphaned. Recovery happens automatically on the next
            // StaleStartingRunService tick: the run id will not appear in the active-slot set,
            // so ReapOrphanedDataRootVolumesAsync removes the volume without manual intervention.
            return Result<ContainerId>.Fail(new Error("Docker.StartFailed", RedactDockerError(ex.Message)));
        }
    }

    public async Task StopAndRemoveAsync(string containerId, CancellationToken cancellationToken)
    {
        string? workerRunId = await ReadWorkerRunIdAsync(containerId, cancellationToken);
        await runtime.StopAsync(containerId, WorkerStopGracePeriodSeconds, cancellationToken);
        await runtime.RemoveAsync(containerId, cancellationToken);
        await TryDeleteRunVolumesAsync(workerRunId, includeHandOff: true, cancellationToken);
    }

    public async Task StopAndRemoveKeepingHandOffAsync(string containerId, CancellationToken cancellationToken)
    {
        string? workerRunId = await ReadWorkerRunIdAsync(containerId, cancellationToken);
        await runtime.StopAsync(containerId, WorkerStopGracePeriodSeconds, cancellationToken);
        await runtime.RemoveAsync(containerId, cancellationToken);
        await TryDeleteRunVolumesAsync(workerRunId, includeHandOff: false, cancellationToken);
    }

    public async Task DeleteHandOffVolumeAsync(WorkerRunId runId, CancellationToken cancellationToken)
    {
        try
        {
            await runtime.RemoveVolumeAsync(WorkerVolumeNames.HandOffVolumeName(runId), force: true, cancellationToken);
        }
        catch (DockerApiException)
        {
            // Best-effort: the orphan sweep removes a Hand-off volume whose run no longer holds one.
        }
    }

    public async Task<bool> ScreenshotsVolumeExistsAsync(IssueId issueId, CancellationToken cancellationToken)
    {
        string name = WorkerVolumeNames.ScreenshotsVolumeName(issueId.Value);
        IReadOnlyList<(string Name, IReadOnlyDictionary<string, string> Labels)> volumes =
            await runtime.ListVolumesByLabelAsync(WorkerVolumeNames.ScreenshotsIssueLabelKey, cancellationToken);
        return volumes.Any(volume => volume.Name == name);
    }

    public Task RemoveScreenshotsVolumeAsync(IssueId issueId, CancellationToken cancellationToken) =>
        runtime.RemoveVolumeAsync(WorkerVolumeNames.ScreenshotsVolumeName(issueId.Value), force: true, cancellationToken);

    public async Task<WorkerStatusProbe> GetStatusAsync(
        string containerId,
        CancellationToken cancellationToken)
    {
        try
        {
            ContainerInspectResponse response = await runtime.InspectAsync(containerId, cancellationToken);

            DateTimeOffset? finishedAt = null;
            if (!string.IsNullOrEmpty(response.State.FinishedAt)
                && DateTimeOffset.TryParse(response.State.FinishedAt, out DateTimeOffset parsed))
            {
                finishedAt = parsed;
            }

            WorkerStatus status = new(
                response.State.Running,
                response.State.Running ? null : (int)Math.Clamp(response.State.ExitCode, int.MinValue, int.MaxValue),
                finishedAt,
                OomKilled: response.State.OOMKilled);

            return new WorkerStatusProbe.Available(status);
        }
        catch (DockerContainerNotFoundException)
        {
            return new WorkerStatusProbe.NotFound();
        }
        catch (Exception ex) when (DockerDaemonConnectivity.IsUnreachable(ex, cancellationToken))
        {
            return new WorkerStatusProbe.Unreachable();
        }
    }

    public async Task<IReadOnlyList<(ContainerId ContainerId, WorkerRunId WorkerRunId)>> ListByLabelAsync(
        CancellationToken cancellationToken)
    {
        ContainersListParameters parameters = new()
        {
            All = true,
            Filters = new Dictionary<string, IDictionary<string, bool>>
            {
                ["label"] = new Dictionary<string, bool>
                {
                    [WorkerRunLabelKey] = true,
                },
            },
        };

        IList<ContainerListResponse> containers = await runtime.ListAsync(parameters, cancellationToken);

        List<(ContainerId ContainerId, WorkerRunId WorkerRunId)> results = [];

        foreach (ContainerListResponse container in containers)
        {
            if (!container.Labels.TryGetValue(WorkerRunLabelKey, out string? labelValue))
            {
                continue;
            }

            if (!Guid.TryParse(labelValue, out Guid guid))
            {
                continue;
            }

            results.Add((ContainerId.From(container.ID), WorkerRunId.From(guid)));
        }

        return results;
    }

    public async IAsyncEnumerable<string> StreamLogsAsync(
        string containerId,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (string line in runtime.StreamLogsAsync(containerId, cancellationToken)
            .WithCancellation(cancellationToken))
        {
            yield return SecretRedactor.Redact(line);
        }
    }

    public async Task<string?> GetLogsAsync(
        string containerId,
        int tailLines,
        CancellationToken cancellationToken)
    {
        string? raw = await runtime.GetLogsAsync(containerId, tailLines, cancellationToken);
        if (raw is null)
        {
            return null;
        }

        string redacted = SecretRedactor.Redact(raw);
        return redacted.Length > ContainerOutputMaxBytes
            ? redacted[^ContainerOutputMaxBytes..]
            : redacted;
    }

    public async Task<string?> GetFullLogAsync(string containerId, CancellationToken cancellationToken)
    {
        string? raw = await runtime.GetAllLogsAsync(containerId, cancellationToken);

        return raw is null ? null : SecretRedactor.Redact(raw);
    }

    public async Task StopContainerAsync(string containerId, CancellationToken cancellationToken)
    {
        await runtime.StopAsync(containerId, WorkerStopGracePeriodSeconds, cancellationToken);
    }

    public async Task RemoveContainerAsync(string containerId, CancellationToken cancellationToken)
    {
        string? workerRunId = await ReadWorkerRunIdAsync(containerId, cancellationToken);
        await runtime.RemoveAsync(containerId, cancellationToken);
        await TryDeleteRunVolumesAsync(workerRunId, includeHandOff: true, cancellationToken);
    }

    public async Task ReapOrphanedDataRootVolumesAsync(
        IReadOnlySet<WorkerRunId> activeRunIds,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<(string Name, IReadOnlyDictionary<string, string> Labels)> volumes =
            await runtime.ListVolumesByLabelAsync(WorkerRunLabelKey, cancellationToken);

        // Reap is keyed on the label, not the name prefix, because the label is the authoritative
        // ownership marker. The label "foundry.worker-run-id" is only ever placed on worker
        // containers, data-root volumes and Hand-off volumes, so querying by it is a sufficient filter. Volumes
        // that carry the label but have an unparseable or missing run-id are skipped — they were
        // not created by this orchestrator in a recognisable way and are left untouched.
        foreach ((string name, IReadOnlyDictionary<string, string> labels) in volumes)
        {
            if (!labels.TryGetValue(WorkerRunLabelKey, out string? labelValue))
            {
                continue;
            }

            if (!Guid.TryParse(labelValue, out Guid guid))
            {
                continue;
            }

            WorkerRunId runId = WorkerRunId.From(guid);

            if (activeRunIds.Contains(runId))
            {
                continue;
            }

            try
            {
                await runtime.RemoveVolumeAsync(name, force: true, cancellationToken);
            }
            catch (DockerApiException)
            {
                // Best-effort per-volume reap — a single remove failure must not abort the sweep.
                // Continue removing remaining orphaned volumes.
            }
        }
    }

    private async Task<string?> ReadWorkerRunIdAsync(
        string containerId,
        CancellationToken cancellationToken)
    {
        ContainerInspectResponse response = await runtime.InspectAsync(containerId, cancellationToken);

        if (response.Config?.Labels is null)
        {
            return null;
        }

        return response.Config.Labels.TryGetValue(WorkerRunLabelKey, out string? runId) ? runId : null;
    }

    // The run's container is gone, so neither of its per-run volumes is mounted any more: the rootless daemon's
    // data-root and the Hand-off volume (ADR 0100).
    private async Task TryDeleteRunVolumesAsync(
        string? workerRunId,
        bool includeHandOff,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(workerRunId) || !Guid.TryParse(workerRunId, out Guid guid))
        {
            return;
        }

        WorkerRunId runId = WorkerRunId.From(guid);
        string[] volumeNames = includeHandOff
            ? [WorkerVolumeNames.DataRootVolumeName(runId), WorkerVolumeNames.HandOffVolumeName(runId)]
            : [WorkerVolumeNames.DataRootVolumeName(runId)];
        foreach (string volumeName in volumeNames)
        {
            try
            {
                await runtime.RemoveVolumeAsync(volumeName, force: false, cancellationToken);
            }
            catch (DockerApiException)
            {
                // Best-effort teardown — swallow Docker errors on volume removal.
            }
        }
    }
}
