using Docker.DotNet;
using Docker.DotNet.Models;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.Checks;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Shared.Infrastructure.Docker;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Infrastructure;

internal sealed class DockerChecksContainer(
    IDockerContainerRuntime runtime,
    TimeProvider timeProvider,
    ILogger<DockerChecksContainer> logger)
    : IChecksContainer
{
    public async Task<ChecksAttempt> RunAsync(ChecksContainerRequest request, CancellationToken cancellationToken)
    {
        WorkerContainerSpec spec = ChecksContainerSpec.For(request);
        string[] secrets = [request.SourceToken.Value];
        string? containerId = null;

        try
        {
            containerId = await runtime.CreateAndStartAsync(DockerWorkerOrchestrator.ToCreateParameters(spec), cancellationToken);
            bool exited = await ExitedWithinTimeoutAsync(containerId, cancellationToken);
            string? log = await runtime.GetAllLogsAsync(containerId, cancellationToken);
            string tail = ChecksOutput.Tail(log, secrets);

            if (!exited)
            {
                return new ChecksAttempt(new ChecksRunResult.Failed(ExitCode: null), tail);
            }

            ContainerInspectResponse inspect = await runtime.InspectAsync(containerId, cancellationToken);

            return inspect.State?.OOMKilled == true
                ? new ChecksAttempt(new ChecksRunResult.CouldNotRun(ChecksRunFault.OutOfMemory), tail)
                : new ChecksAttempt(ChecksOutput.ReadResult(log), tail);
        }
        catch (DockerApiException ex)
        {
            string error = DockerWorkerOrchestrator.RedactDockerError(ex.Message);
            logger.LogWarning("Checks run {ChecksRunId} could not run its container: {Error}", request.RunId.Value, error);
            return new ChecksAttempt(
                new ChecksRunResult.CouldNotRun(ChecksRunFault.ContainerFailed),
                ChecksOutput.Tail($"Docker could not run the checks container: {error}", secrets));
        }
        finally
        {
            if (containerId is not null)
            {
                await TryRemoveContainerAsync(containerId);
            }
        }
    }

    public async Task RemoveLeftoversAsync(CancellationToken cancellationToken)
    {
        IList<ContainerListResponse> containers = await runtime.ListAsync(
            new ContainersListParameters
            {
                All = true,
                Filters = new Dictionary<string, IDictionary<string, bool>>
                {
                    ["label"] = new Dictionary<string, bool> { [ChecksContainerSpec.RunIdLabelKey] = true },
                },
            },
            cancellationToken);

        foreach (ContainerListResponse container in containers)
        {
            await TryRemoveContainerAsync(container.ID);
        }

        IReadOnlyList<(string Name, IReadOnlyDictionary<string, string> Labels)> volumes =
            await runtime.ListVolumesByLabelAsync(HandOffVolume.ChecksRunLabelKey, cancellationToken);

        foreach ((string name, _) in volumes)
        {
            await TryRemoveVolumeAsync(name);
        }
    }

    public Task RemoveHandOffVolumeAsync(ChecksRunId runId, CancellationToken cancellationToken) =>
        TryRemoveVolumeAsync(WorkerVolumeNames.HandOffVolumeName(runId));

    private async Task<bool> ExitedWithinTimeoutAsync(string containerId, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = new(ChecksContainerSpec.Timeout, timeProvider);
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

    // Removal also stops a run that timed out and deletes its scratch volumes, the nested daemon's data-root included.
    // It runs even when Foundry is stopping, so the Run Source Token in the container's environment never outlives it.
    private async Task TryRemoveContainerAsync(string containerId)
    {
        try
        {
            await runtime.RemoveAsync(containerId, CancellationToken.None);
        }
#pragma warning disable CA1031 // Removal is best-effort; the next launch and the transient-container reaper retry it.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            logger.LogWarning(
                "Could not remove checks container {ContainerId}: {Error}",
                containerId,
                SecretRedactor.Redact(ex.Message));
        }
    }

    private async Task TryRemoveVolumeAsync(string name)
    {
        try
        {
            await runtime.RemoveVolumeAsync(name, force: true, CancellationToken.None);
        }
#pragma warning disable CA1031 // Removal is best-effort; the next launch removes a leftover volume again.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            logger.LogWarning("Could not remove checks volume {Volume}: {Error}", name, SecretRedactor.Redact(ex.Message));
        }
    }
}
