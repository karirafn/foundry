using System.Text.Json.Serialization;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>
/// The verdict of a finished Checks Run, read from the Checks Script's exit code (ADR 0146): 0 passes, 127 and
/// container faults mean the checks could not run, and any other exit fails.
/// </summary>
[JsonConverter(typeof(ChecksRunResultJsonConverter))]
public abstract record ChecksRunResult
{
    private ChecksRunResult()
    {
    }

    /// <summary>The Checks Script exited 0.</summary>
    public sealed record Passed : ChecksRunResult;

    /// <summary>
    /// The Checks Script exited with <paramref name="ExitCode"/>, or, when it is <see langword="null"/>, was still
    /// running at the run's 30-minute deadline.
    /// </summary>
    public sealed record Failed(int? ExitCode) : ChecksRunResult;

    /// <summary>The checks could not run, so no verdict on the code exists; <paramref name="Fault"/> names why.</summary>
    public sealed record CouldNotRun(ChecksRunFault Fault) : ChecksRunResult;

    /// <summary>The commit has no <c>.foundry/checks.sh</c>, so nothing was checked.</summary>
    public sealed record NoChecksScript : ChecksRunResult;
}

/// <summary>Why a Checks Run could not run.</summary>
public enum ChecksRunFault
{
    /// <summary>The Checks Script exited 127: a command it needs is not in the worker image.</summary>
    CommandNotFound,

    /// <summary>The container was killed for running out of memory.</summary>
    OutOfMemory,

    /// <summary>Docker could not create or start the container.</summary>
    ContainerFailed,

    /// <summary>The Publisher could not bundle the commit for the container.</summary>
    BundleFailed,

    /// <summary>The container could not clone the bundled commit or was given bad input.</summary>
    SetupFailed,

    /// <summary>The nested Docker daemon did not start and the Checks Script then failed.</summary>
    DaemonFailed,

    /// <summary>The container exited without reporting a result.</summary>
    NoResult,
}
