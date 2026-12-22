using System.Globalization;
using System.Text;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Modules.Workers.Features.Publisher;

namespace Foundry.Modules.Workers.Features.Checks;

/// <summary>
/// A Checks Run's container (ADR 0146): the worker image under the worker hardening, running <see cref="ChecksScript"/>
/// with the run's Hand-off volume read-only. It holds no provider token and no Claude credential: only the attempt's
/// Run Source Token, inside the proxy <c>nuget.config</c>. With nested Docker on, it gets the
/// <see cref="RootlessDindRunSpec"/> allowances and its daemon's data-root on a volume removed with the container.
/// </summary>
internal static class ChecksContainerSpec
{
    public const string ChecksScript = "/opt/foundry/checks.sh";

    /// <summary>Not <c>foundry.worker-run-id</c>: the orchestrator lists containers with that label as workers.</summary>
    public const string RunIdLabelKey = HandOffVolume.ChecksRunLabelKey;

    /// <summary>Lets the transient-container reaper remove a checks container a Foundry crash left behind once it exits.</summary>
    public const string TransientLabelKey = "foundry.transient";

    public const string NuGetConfigVariable = "FOUNDRY_NUGET_CONFIG";
    public const string PackageProxyUrlVariable = "FOUNDRY_PACKAGE_PROXY_URL";
    public const string NestedDockerVariable = "FOUNDRY_NESTED_DOCKER";
    public const string DeadlineVariable = "FOUNDRY_CHECKS_DEADLINE_SECONDS";

    /// <summary>How long a Checks Run may take from its container's start; the host owns it.</summary>
    internal static readonly TimeSpan Timeout = TimeSpan.FromMinutes(30);

    /// <summary>Leaves the host time for <c>timeout --kill-after=10</c>, its log read and the container's removal.</summary>
    internal static readonly TimeSpan DeadlineMargin = TimeSpan.FromSeconds(60);

    public static WorkerContainerSpec For(ChecksContainerRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        Dictionary<string, string> environment = new()
        {
            [ReviewDispatch.ReviewCommitVariable] = request.Commit.Value,
            [DeadlineVariable] = ((int)(Timeout - DeadlineMargin).TotalSeconds).ToString(CultureInfo.InvariantCulture),
        };

        if (request.NuGetConfig is { } nuGetConfig)
        {
            environment[NuGetConfigVariable] = Convert.ToBase64String(Encoding.UTF8.GetBytes(nuGetConfig.Xml));
            environment[PackageProxyUrlVariable] = nuGetConfig.ProxyBaseUrl.AbsoluteUri;
        }

        if (request.NestedDocker)
        {
            environment[NestedDockerVariable] = "1";
        }

        Dictionary<string, string> labels = new()
        {
            [RunIdLabelKey] = request.RunId.Value.ToString(),
            [TransientLabelKey] = "true",
        };

        WorkerContainerSpec spec = WorkerHardeningSpec.Apply(new(
            request.ImageTag,
            environment,
            labels,
            [ChecksScript])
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

        return request.NestedDocker
            ? spec with
            {
                Capabilities = RootlessDindRunSpec.Capabilities,
                SecurityOptions = RootlessDindRunSpec.SecurityOptions,
                Devices = RootlessDindRunSpec.Devices,
                UnmaskSystemPaths = RootlessDindRunSpec.UnmaskSystemPaths,
                ScratchVolumePaths = [.. spec.ScratchVolumePaths, RootlessDindRunSpec.DataRootContainerPath],
            }
            : spec;
    }
}
