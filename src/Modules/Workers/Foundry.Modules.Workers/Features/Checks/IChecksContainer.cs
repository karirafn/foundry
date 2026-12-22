using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Workers.Features.Checks;

/// <summary>Runs a Checks Run attempt's container and cleans up what checks containers leave behind.</summary>
internal interface IChecksContainer
{
    /// <summary>
    /// Runs the container to its end, or to <see cref="ChecksContainerSpec.Timeout"/>, and removes it. Never throws for a
    /// Docker fault: one is <see cref="ChecksRunFault.ContainerFailed"/>.
    /// </summary>
    Task<ChecksAttempt> RunAsync(ChecksContainerRequest request, CancellationToken cancellationToken);

    /// <summary>Force-removes every checks container and every Checks Run Hand-off volume, best-effort.</summary>
    Task RemoveLeftoversAsync(CancellationToken cancellationToken);

    /// <summary>Removes the run's Hand-off volume, best-effort.</summary>
    Task RemoveHandOffVolumeAsync(ChecksRunId runId, CancellationToken cancellationToken);
}

/// <summary>What one attempt ended with, and the end of its output, redacted.</summary>
internal sealed record ChecksAttempt(ChecksRunResult Result, string LogTail);
