using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Workers.Features.Publisher;

/// <summary>
/// The Hand-off volume a Prepare writes its base bundle to, and the label naming the volume's owner. A Checks Run's
/// volume carries its own label, never <c>foundry.worker-run-id</c>: the orphan sweep removes every volume with that
/// label whose worker run is not active.
/// </summary>
internal sealed record HandOffVolume(string Name, string OwnerLabelKey, Guid OwnerId)
{
    public const string WorkerRunLabelKey = "foundry.worker-run-id";

    public const string ChecksRunLabelKey = "foundry.checks-run-id";

    public static HandOffVolume ForRun(WorkerRunId runId) =>
        new(WorkerVolumeNames.HandOffVolumeName(runId), WorkerRunLabelKey, runId.Value);

    public static HandOffVolume ForChecksRun(ChecksRunId checksRunId) =>
        new(WorkerVolumeNames.HandOffVolumeName(checksRunId), ChecksRunLabelKey, checksRunId.Value);
}
