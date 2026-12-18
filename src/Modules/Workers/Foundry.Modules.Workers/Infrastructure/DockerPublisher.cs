using Docker.DotNet;
using Docker.DotNet.Models;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.HostProbe;
using Foundry.Modules.Workers.Features.Publisher.PackageProxyProbe;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.Modules.Workers.Features.Publisher.Publish;
using Foundry.Modules.Workers.Features.Publisher.Rebase;
using Foundry.Modules.Workers.Features.Publisher.Restore;
using Foundry.Shared.Infrastructure.Docker;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Infrastructure;

internal sealed class DockerPublisher(IDockerContainerRuntime runtime, ILogger<DockerPublisher> logger)
    : IPublisher, IPackageProxyProbe
{
    private const string WorkerRunLabelKey = "foundry.worker-run-id";
    private const string ManagedLabelKey = "foundry.managed";

    /// <summary>Bounds a Prepare that hangs (a stalled provider), so the dispatch fails rather than waiting forever.</summary>
    private static readonly TimeSpan PrepareTimeout = TimeSpan.FromMinutes(15);

    /// <summary>Bounds a Publish that hangs; the attempt fails transiently and is retried with backoff.</summary>
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromMinutes(15);

    /// <summary>Bounds a probe: it is one ls-remote or one request, so one that stalls this long is inconclusive.</summary>
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMinutes(2);

    public async Task<PrepareOutcome> PrepareAsync(PrepareRequest request, CancellationToken cancellationToken)
    {
        WorkerContainerSpec spec = PublisherContainerSpec.ForPrepare(request);
        string? containerId = null;

        try
        {
            await CreateHandOffVolumeAsync(request.RunId, cancellationToken);
            containerId = await runtime.CreateAndStartAsync(DockerWorkerOrchestrator.ToCreateParameters(spec), cancellationToken);

            long? exitCode = await WaitWithinTimeoutAsync(containerId, PrepareTimeout, cancellationToken);

            if (exitCode is null)
            {
                return new PrepareOutcome.Failed(new FailureReason.ContainerError(
                    $"The Publisher did not prepare the run's base within {PrepareTimeout.TotalMinutes:0} minutes."));
            }

            string? log = await runtime.GetAllLogsAsync(containerId, cancellationToken);
            return PrepareOutputParser.Parse(
                exitCode.Value,
                log,
                expectsRunBranch: request.RunBranch is not null,
                expectsReviewPacket: request.Review is not null);
        }
        catch (DockerApiException ex)
        {
            return new PrepareOutcome.Failed(new FailureReason.ContainerError(
                $"The Publisher could not run: {DockerWorkerOrchestrator.RedactDockerError(ex.Message)}"));
        }
        finally
        {
            if (containerId is not null)
            {
                await TryRemoveAsync(containerId);
            }
        }
    }

    public async Task<AuditPrepareOutcome> PrepareAuditAsync(AuditPrepareRequest request, CancellationToken cancellationToken)
    {
        WorkerContainerSpec spec = PublisherContainerSpec.ForAudit(request);
        string? containerId = null;

        try
        {
            await CreateHandOffVolumeAsync(request.RunId, cancellationToken);
            containerId = await runtime.CreateAndStartAsync(
                DockerWorkerOrchestrator.ToCreateParameters(spec),
                cancellationToken,
                spec.Files);

            long? exitCode = await WaitWithinTimeoutAsync(containerId, PrepareTimeout, cancellationToken);

            if (exitCode is null)
            {
                return new AuditPrepareOutcome.Failed(new FailureReason.ContainerError(
                    $"The Publisher did not prepare the audit input within {PrepareTimeout.TotalMinutes:0} minutes."));
            }

            string? log = await runtime.GetAllLogsAsync(containerId, cancellationToken);
            return AuditOutputParser.Parse(exitCode.Value, log, request.Source?.Commit, request.Target is not null);
        }
        catch (DockerApiException ex)
        {
            return new AuditPrepareOutcome.Failed(new FailureReason.ContainerError(
                $"The Publisher could not run: {DockerWorkerOrchestrator.RedactDockerError(ex.Message)}"));
        }
        finally
        {
            if (containerId is not null)
            {
                await TryRemoveAsync(containerId);
            }
        }
    }

    public async Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken cancellationToken)
    {
        WorkerContainerSpec spec = PublisherContainerSpec.ForPublish(request);
        string? containerId = null;

        try
        {
            if (request.Screenshots is not null)
            {
                await CreateScreenshotsVolumeAsync(request.IssueId, cancellationToken);
            }

            containerId = await runtime.CreateAndStartAsync(DockerWorkerOrchestrator.ToCreateParameters(spec), cancellationToken);

            long? exitCode = await WaitWithinTimeoutAsync(containerId, PublishTimeout, cancellationToken);

            if (exitCode is null)
            {
                return new PublishResult.Failed(
                    $"The Publisher did not publish the run within {PublishTimeout.TotalMinutes:0} minutes.",
                    PublishFailureKind.Transient);
            }

            string? log = await runtime.GetAllLogsAsync(containerId, cancellationToken);
            return PublishOutputParser.Parse(exitCode.Value, log);
        }
        catch (DockerApiException ex)
        {
            return new PublishResult.Failed(
                $"The Publisher could not run: {DockerWorkerOrchestrator.RedactDockerError(ex.Message)}",
                PublishFailureKind.Transient);
        }
        finally
        {
            if (containerId is not null)
            {
                await TryRemoveAsync(containerId);
            }
        }
    }

    public async Task<HostProbeOutcome> ProbeAsync(HostProbeRequest request, CancellationToken cancellationToken)
    {
        WorkerContainerSpec spec = PublisherContainerSpec.ForProbe(request);
        string? containerId = null;

        try
        {
            containerId = await runtime.CreateAndStartAsync(DockerWorkerOrchestrator.ToCreateParameters(spec), cancellationToken);

            long? exitCode = await WaitWithinTimeoutAsync(containerId, ProbeTimeout, cancellationToken);

            if (exitCode is null)
            {
                return new HostProbeOutcome.Inconclusive(
                    $"The Publisher probe did not finish within {ProbeTimeout.TotalMinutes:0} minutes.");
            }

            string? log = await runtime.GetAllLogsAsync(containerId, cancellationToken);
            return HostProbeOutputParser.Parse(log);
        }
        catch (DockerApiException ex)
        {
            return new HostProbeOutcome.Inconclusive(
                $"The Publisher probe could not run: {DockerWorkerOrchestrator.RedactDockerError(ex.Message)}");
        }
        finally
        {
            if (containerId is not null)
            {
                await TryRemoveAsync(containerId);
            }
        }
    }

    public async Task<RebaseOutcome> RebaseAsync(RebaseRequest request, CancellationToken cancellationToken)
    {
        WorkerContainerSpec spec = PublisherContainerSpec.ForRebase(request);
        string? containerId = null;

        try
        {
            containerId = await runtime.CreateAndStartAsync(DockerWorkerOrchestrator.ToCreateParameters(spec), cancellationToken);

            long? exitCode = await WaitWithinTimeoutAsync(containerId, PublishTimeout, cancellationToken);

            if (exitCode is null)
            {
                return new RebaseOutcome.Failed(
                    $"The Publisher did not rebase the branch within {PublishTimeout.TotalMinutes:0} minutes.",
                    PublishFailureKind.Transient);
            }

            string? log = await runtime.GetAllLogsAsync(containerId, cancellationToken);
            return RebaseOutputParser.Parse(exitCode.Value, log);
        }
        catch (DockerApiException ex)
        {
            return new RebaseOutcome.Failed(
                $"The Publisher could not run: {DockerWorkerOrchestrator.RedactDockerError(ex.Message)}",
                PublishFailureKind.Transient);
        }
        finally
        {
            if (containerId is not null)
            {
                await TryRemoveAsync(containerId);
            }
        }
    }

    public async Task<RestoreOutcome> RestoreAsync(RestoreRequest request, CancellationToken cancellationToken)
    {
        WorkerContainerSpec spec = PublisherContainerSpec.ForRestore(request);
        string? containerId = null;

        try
        {
            containerId = await runtime.CreateAndStartAsync(
                DockerWorkerOrchestrator.ToCreateParameters(spec),
                cancellationToken,
                spec.Files);

            long? exitCode = await WaitWithinTimeoutAsync(containerId, PublishTimeout, cancellationToken);

            if (exitCode is null)
            {
                return new RestoreOutcome.Failed(
                    $"The Publisher did not restore the files within {PublishTimeout.TotalMinutes:0} minutes.");
            }

            string? log = await runtime.GetAllLogsAsync(containerId, cancellationToken);
            return RestoreOutputParser.Parse(exitCode.Value, log);
        }
        catch (DockerApiException ex)
        {
            return new RestoreOutcome.Failed(
                $"The Publisher could not run: {DockerWorkerOrchestrator.RedactDockerError(ex.Message)}");
        }
        finally
        {
            if (containerId is not null)
            {
                await TryRemoveAsync(containerId);
            }
        }
    }

    public async Task<PackageProxyProbeOutcome> ProbeAsync(Uri proxyUrl, string extraHostEntry, CancellationToken cancellationToken)
    {
        WorkerContainerSpec spec = PublisherContainerSpec.ForProxyProbe(proxyUrl, extraHostEntry);
        string? containerId = null;

        try
        {
            containerId = await runtime.CreateAndStartAsync(DockerWorkerOrchestrator.ToCreateParameters(spec), cancellationToken);

            long? exitCode = await WaitWithinTimeoutAsync(containerId, ProbeTimeout, cancellationToken);

            if (exitCode is null)
            {
                return new PackageProxyProbeOutcome.Inconclusive(
                    $"The Publisher proxy-probe did not finish within {ProbeTimeout.TotalMinutes:0} minutes.");
            }

            string? log = await runtime.GetAllLogsAsync(containerId, cancellationToken);
            return PackageProxyProbeOutputParser.Parse(log);
        }
        catch (DockerApiException ex)
        {
            return new PackageProxyProbeOutcome.Inconclusive(
                $"The Publisher proxy-probe could not run: {DockerWorkerOrchestrator.RedactDockerError(ex.Message)}");
        }
        finally
        {
            if (containerId is not null)
            {
                await TryRemoveAsync(containerId);
            }
        }
    }

    private async Task<long?> WaitWithinTimeoutAsync(string containerId, TimeSpan limit, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);

        try
        {
            return await runtime.WaitAsync(containerId, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    // Same per-run pattern as the rootless daemon's data-root volume: labelled with the run ID so the orphan sweep
    // removes it once the run is neither starting nor active.
    private Task CreateHandOffVolumeAsync(WorkerRunId runId, CancellationToken cancellationToken) =>
        runtime.CreateVolumeAsync(
            new VolumesCreateParameters
            {
                Name = WorkerVolumeNames.HandOffVolumeName(runId),
                Labels = new Dictionary<string, string>
                {
                    [ManagedLabelKey] = "true",
                    [WorkerRunLabelKey] = runId.Value.ToString(),
                },
            },
            cancellationToken);

    // Created idempotently on each Publish that lists screenshots. Never labelled with the run: the orphan sweep removes
    // run-labelled volumes once their run ends, and this set must stay for the issue's later review runs.
    private Task CreateScreenshotsVolumeAsync(IssueId issueId, CancellationToken cancellationToken) =>
        runtime.CreateVolumeAsync(
            new VolumesCreateParameters
            {
                Name = WorkerVolumeNames.ScreenshotsVolumeName(issueId.Value),
                Labels = new Dictionary<string, string>
                {
                    [ManagedLabelKey] = "true",
                    [WorkerVolumeNames.ScreenshotsIssueLabelKey] = issueId.Value.ToString(),
                },
            },
            cancellationToken);

    // Removal also stops a Publisher that timed out, and deletes its anonymous scratch volumes; the Hand-off volume is
    // named, so it stays for the worker. It runs even when the dispatch was cancelled, so a token never outlives it.
    private async Task TryRemoveAsync(string containerId)
    {
        try
        {
            await runtime.RemoveAsync(containerId, CancellationToken.None);
        }
#pragma warning disable CA1031 // Removal is best-effort; the transient-container reaper removes an exited leftover.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            logger.LogWarning(
                "Could not remove Publisher container {ContainerId}: {Error}",
                containerId,
                SecretRedactor.Redact(ex.Message));
        }
    }
}
