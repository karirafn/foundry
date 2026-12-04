using System.Globalization;
using System.Text;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Dispatch;

namespace Foundry.Modules.Workers.Features.DependencyScan;

/// <summary>
/// The Dependency Scan's container: the worker image under the worker hardening, running <see cref="ScanScript"/>
/// with the run's Hand-off volume read-only. It holds no provider token and no Claude credential: only the run's Run
/// Source Token, inside the proxy <c>nuget.config</c>, as the review container does.
/// </summary>
internal static class DependencyScanContainerSpec
{
    public const string ScanScript = "/opt/foundry/scan.sh";

    /// <summary>Not <c>foundry.worker-run-id</c>: the orchestrator lists containers with that label as workers.</summary>
    public const string RunIdLabelKey = "foundry.scan-run-id";

    /// <summary>Lets the transient-container reaper remove a scan container a Foundry crash left behind once it exits.</summary>
    public const string TransientLabelKey = "foundry.transient";

    public const string BaseDefaultShaVariable = "BASE_DEFAULT_SHA";
    public const string NuGetConfigVariable = "FOUNDRY_NUGET_CONFIG";
    public const string PackageProxyUrlVariable = "FOUNDRY_PACKAGE_PROXY_URL";

    public const string ScanDeadlineVariable = "FOUNDRY_SCAN_DEADLINE_SECONDS";

    /// <summary>Bounds a scan whose restore hangs, so the review starts with the scan failed rather than waiting forever.</summary>
    internal static readonly TimeSpan ScanTimeout = TimeSpan.FromMinutes(15);

    /// <summary>Leaves the host time for <c>timeout --kill-after=10</c>, its log read and the container's removal.</summary>
    internal static readonly TimeSpan ScanDeadlineMargin = TimeSpan.FromSeconds(60);

    public static WorkerContainerSpec For(DependencyScanRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        Dictionary<string, string> environment = new()
        {
            [ReviewDispatch.ReviewCommitVariable] = request.ReviewCommit.Value,
            [BaseDefaultShaVariable] = request.DefaultBranchHead.Value,
            [ScanDeadlineVariable] = ((int)(ScanTimeout - ScanDeadlineMargin).TotalSeconds).ToString(CultureInfo.InvariantCulture),
        };

        // The same base64 config and proxy URL the review container gets, so the scan restores what the run would.
        if (request.NuGetConfig is { } nuGetConfig)
        {
            environment[NuGetConfigVariable] = Convert.ToBase64String(Encoding.UTF8.GetBytes(nuGetConfig.Xml));
            environment[PackageProxyUrlVariable] = nuGetConfig.ProxyBaseUrl.AbsoluteUri;
        }

        Dictionary<string, string> labels = new()
        {
            [RunIdLabelKey] = request.RunId.Value.ToString(),
            [TransientLabelKey] = "true",
        };

        return WorkerHardeningSpec.Apply(new(
            request.ImageTag,
            environment,
            labels,
            [ScanScript])
        {
            MemoryLimitMb = request.Limits.MemoryLimitMb,
            CpuLimit = request.Limits.CpuLimit,
            PidsLimit = request.Limits.PidsLimit,
            VolumeMounts =
            [
                new VolumeMount(WorkerVolumeNames.HandOffVolumeName(request.RunId), WorkerVolumeNames.HandOffContainerPath, ReadOnly: true),
            ],
            ExtraHosts = [request.ExtraHostEntry],
        });
    }
}
