using Docker.DotNet;

using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.DependencyScan;
using Foundry.Shared.Infrastructure.Docker;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Infrastructure;

internal sealed class DockerDependencyScanner(
    IDockerContainerRuntime runtime,
    TimeProvider timeProvider,
    ILogger<DockerDependencyScanner> logger)
    : IDependencyScanner
{
    /// <summary>Bounds a scan whose restore hangs, so the review starts with the scan failed rather than waiting forever.</summary>
    private static readonly TimeSpan ScanTimeout = TimeSpan.FromMinutes(15);

    public async Task<DependencyScanFacts> ScanAsync(DependencyScanRequest request, CancellationToken cancellationToken)
    {
        WorkerContainerSpec spec = DependencyScanContainerSpec.For(request);
        string? containerId = null;

        try
        {
            containerId = await runtime.CreateAndStartAsync(DockerWorkerOrchestrator.ToCreateParameters(spec), cancellationToken);

            if (!await ExitedWithinTimeoutAsync(containerId, cancellationToken))
            {
                logger.LogWarning(
                    "The dependency scan of run {WorkerRunId} did not finish within {Minutes} minutes.",
                    request.RunId,
                    ScanTimeout.TotalMinutes);
                return DependencyScanFacts.Failed(ScanFailureReason.Timeout);
            }

            string? log = await runtime.GetAllLogsAsync(containerId, cancellationToken);
            return DependencyScanOutputParser.Parse(log);
        }
        catch (DockerApiException ex)
        {
            logger.LogWarning(
                "The dependency scan of run {WorkerRunId} could not run: {Error}",
                request.RunId,
                DockerWorkerOrchestrator.RedactDockerError(ex.Message));
            return DependencyScanFacts.Failed(ScanFailureReason.ToolError);
        }
        finally
        {
            if (containerId is not null)
            {
                await TryRemoveAsync(containerId);
            }
        }
    }

    private async Task<bool> ExitedWithinTimeoutAsync(string containerId, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = new(ScanTimeout, timeProvider);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

        try
        {
            await runtime.WaitAsync(containerId, linked.Token);
            return true;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    // Removal also stops a scan that timed out and deletes its scratch volumes. It runs even when the dispatch was
    // cancelled, so the Run Source Token in the container's environment never outlives it.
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
                "Could not remove dependency scan container {ContainerId}: {Error}",
                containerId,
                SecretRedactor.Redact(ex.Message));
        }
    }
}
