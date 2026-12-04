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
    private const int OutputTailLineCount = 200;

    private const string Redacted = "[redacted]";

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
                    DependencyScanContainerSpec.ScanTimeout.TotalMinutes);
                await TryLogOutputTailOfTimedOutScanAsync(containerId, request, cancellationToken);
                return DependencyScanFacts.Failed(ScanFailureReason.Timeout);
            }

            string? log = await runtime.GetAllLogsAsync(containerId, cancellationToken);
            DependencyScanFacts scan = DependencyScanOutputParser.Parse(log);

            if (scan.HasFailedTool)
            {
                LogOutputTail(log, request);
            }

            return scan;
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

    // A timed-out container is still present until removal, so its output, including the restore log scan.sh prints to
    // stderr, can still be read. The read is best-effort: it never replaces the timeout result or skips removal.
    private async Task TryLogOutputTailOfTimedOutScanAsync(
        string containerId,
        DependencyScanRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            string? log = await runtime.GetAllLogsAsync(containerId, cancellationToken);
            LogOutputTail(log, request);
        }
#pragma warning disable CA1031 // The output tail is a diagnostic; no failure to read it may change the scan's result.
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            logger.LogWarning(
                "Could not read the output of dependency scan of run {WorkerRunId}: {Error}",
                request.RunId,
                SecretRedactor.Redact(ex.Message));
        }
    }

    private void LogOutputTail(string? log, DependencyScanRequest request)
    {
        if (string.IsNullOrEmpty(log))
        {
            return;
        }

        string[] lines = log.Split('\n');
        int lineCount = lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
        string[] tail = lines[Math.Max(0, lineCount - OutputTailLineCount)..lineCount];

        logger.LogWarning(
            "The dependency scan of run {WorkerRunId} did not fully succeed; the last {LineCount} lines of its output:\n{OutputTail}",
            request.RunId,
            tail.Length,
            Redact(string.Join('\n', tail), request.SourceToken));
    }

    // The run's proxy nuget.config holds the Run Source Token as its ClearTextPassword, so a tool echoing that config
    // would put the token in the scan's output.
    private static string Redact(string output, RunSourceToken sourceToken) =>
        SecretRedactor.Redact(output.Replace(sourceToken.Value, Redacted, StringComparison.Ordinal));

    private async Task<bool> ExitedWithinTimeoutAsync(string containerId, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = new(DependencyScanContainerSpec.ScanTimeout, timeProvider);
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
