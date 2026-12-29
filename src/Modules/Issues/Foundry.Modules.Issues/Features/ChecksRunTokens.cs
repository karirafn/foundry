using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Issues.Features;

internal static class ChecksRunTokens
{
    internal static ChecksRunDetails QueuedRun(ChecksRunSnapshot run, ChecksRunWaitDetails? wait) =>
        new(
            run.HeadCommit,
            ChecksRunDetails.QueuedState,
            StartedAt: null,
            Result: null,
            ExitCode: null,
            Fault: null,
            DurationSeconds: null,
            LogTail: null,
            wait);

    internal static string WaitToken(ChecksRunWait wait) =>
        wait switch
        {
            ChecksRunWait.Docker => ChecksRunWaitDetails.DockerReason,
            ChecksRunWait.WorkerImage => ChecksRunWaitDetails.WorkerImageReason,
            ChecksRunWait.ProviderHost => ChecksRunWaitDetails.ProviderHostReason,
            ChecksRunWait.StartingShortly => ChecksRunWaitDetails.StartingShortlyReason,
            _ => throw new InvalidOperationException($"Unknown checks run wait {wait.GetType().Name}."),
        };

    internal static string ResultToken(ChecksRunResult result) =>
        result switch
        {
            ChecksRunResult.Passed => ChecksRunDetails.PassedResult,
            ChecksRunResult.Failed => ChecksRunDetails.FailedResult,
            ChecksRunResult.CouldNotRun => ChecksRunDetails.CouldNotRunResult,
            ChecksRunResult.NoChecksScript => ChecksRunDetails.NoChecksScriptResult,
            _ => throw new InvalidOperationException($"Unknown checks run result {result.GetType().Name}."),
        };

    internal static string FaultToken(ChecksRunFault fault) =>
        fault switch
        {
            ChecksRunFault.CommandNotFound => "command_not_found",
            ChecksRunFault.OutOfMemory => "out_of_memory",
            ChecksRunFault.ContainerFailed => "container_failed",
            ChecksRunFault.BundleFailed => "bundle_failed",
            ChecksRunFault.SetupFailed => "setup_failed",
            ChecksRunFault.DaemonFailed => "daemon_failed",
            ChecksRunFault.NoResult => "no_result",
            _ => throw new InvalidOperationException($"Unknown checks run fault {fault}."),
        };
}
