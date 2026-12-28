using Foundry.Modules.Workers.Features.Publisher.HostProbe;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.Modules.Workers.Features.Publisher.Publish;
using System.Diagnostics;
using System.Globalization;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Publisher.Rebase;
using Foundry.Modules.Workers.Features.Publisher.Restore;
using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.Modules.Workers.Features.Publisher;

/// <summary>The Publisher's container (ADR 0100): the Publisher image under the worker hardening with no capability back.</summary>
internal static class PublisherContainerSpec
{
    public const string RunIdLabelKey = "foundry.publisher-run-id";

    /// <summary>
    /// Lets the transient-container reaper remove a Publisher container a Foundry crash left behind once it exits;
    /// a Publisher container is never needed after Foundry has read its exit.
    /// </summary>
    public const string TransientLabelKey = "foundry.transient";

    // workers/publisher/Dockerfile runs the Publisher as this uid and gid.
    private const int PublisherUid = 10001;

    // rwxr-xr-x and rw-r--r--: the worker, running as another user, reads the audit input.
    private const int DirectoryMode = 0b111_101_101;
    private const int FileMode = 0b110_100_100;

    // r--------: only the Publisher reads the restore request.
    private const int RestoreRequestFileMode = 0b100_000_000;

    private const int ProbeMemoryLimitMb = 256;
    private const double ProbeCpuLimit = 0.5;
    private const int ProbePidsLimit = 128;

    public static WorkerContainerSpec ForPrepare(PrepareRequest request)
    {
        Dictionary<string, string> environment = new()
        {
            ["CLONE_URL"] = request.CloneUrl.ToString(),
            ["GIT_PAT"] = request.GitPat,
        };

        if (request.RunBranch is { } runBranch)
        {
            environment["RUN_BRANCH"] = runBranch.Value;
        }

        if (request.Review is { } review)
        {
            environment["REVIEW_BRANCH"] = review.Branch.Value;
            environment["REVIEW_COMMIT"] = review.Commit.Value;
        }

        return Build(request.HandOff, environment, "prepare", request.Limits);
    }

    public static WorkerContainerSpec ForAudit(AuditPrepareRequest request)
    {
        Dictionary<string, string> environment = [];

        if (request.Source is { } source)
        {
            environment["CLONE_URL"] = source.CloneUrl.ToString();
            environment["GIT_PAT"] = source.GitPat;
            environment["SOURCE_COMMIT"] = source.Commit.Value;
        }

        if (request.Target is { } target)
        {
            environment["TARGET_CLONE_URL"] = target.CloneUrl.ToString();
            environment["TARGET_GIT_PAT"] = target.GitPat;
        }

        return Build(HandOffVolume.ForRun(request.RunId), environment, "audit", request.Limits) with { Files = AuditFiles(request) };
    }

    // The input grows with the data it describes, so it travels as files rather than env vars (ADR 0138). Owned by the
    // Publisher's uid, as the tar header sets the owner, so it can still write in/source.bundle beside them.
    private static List<ContainerFile> AuditFiles(AuditPrepareRequest request)
    {
        string inputDirectory = $"{WorkerVolumeNames.HandOffContainerPath}/in";
        string auditDirectory = $"{inputDirectory}/audit";

        List<ContainerFile> files =
        [
            new ContainerFile.Directory(inputDirectory, PublisherUid, PublisherUid, DirectoryMode),
            new ContainerFile.Directory(auditDirectory, PublisherUid, PublisherUid, DirectoryMode),
        ];

        switch (request.Input)
        {
            case AuditInputFiles.Retrospective retrospective:
                files.Add(AuditFile(auditDirectory, "packet.json", retrospective.PacketJson));
                files.Add(AuditFile(auditDirectory, "suggestions.json", retrospective.SuggestionsJson));
                files.Add(AuditFile(auditDirectory, "repositories.json", retrospective.RepositoriesJson));

                if (retrospective.TrackRecordJson is { } trackRecord)
                {
                    files.Add(AuditFile(auditDirectory, "track-record.json", trackRecord));
                }

                if (retrospective.FrictionJson is { } friction)
                {
                    files.Add(AuditFile(auditDirectory, "friction.json", friction));
                }

                break;

            case AuditInputFiles.Vetting vetting:
                files.Add(AuditFile(auditDirectory, "suggestion.json", vetting.SuggestionJson));
                files.Add(AuditFile(auditDirectory, "dismissals.json", vetting.DismissalsJson));
                break;

            default:
                throw new UnreachableException($"Unknown audit input: {request.Input.GetType().Name}");
        }

        return files;
    }

    private static ContainerFile.Regular AuditFile(string directory, string name, string content) =>
        new($"{directory}/{name}", content, PublisherUid, PublisherUid, FileMode);

    public static WorkerContainerSpec ForPublish(PublishRequest request)
    {
        Dictionary<string, string> environment = new()
        {
            ["CLONE_URL"] = request.CloneUrl.ToString(),
            ["GIT_PAT"] = request.GitPat,
            ["RUN_BRANCH"] = request.RunBranch.Value,
            ["RUN_ID"] = request.RunId.Value.ToString(),
            ["BASE_DEFAULT_SHA"] = request.Base.DefaultBranchHead.Value,
            ["AUTHOR_NAME"] = request.Identity.Name,
            ["AUTHOR_EMAIL"] = request.Identity.Email,
        };

        if (request.Base.RunBranchHead is { } runBranchHead)
        {
            environment["BASE_BRANCH_SHA"] = runBranchHead.Value;
        }

        if (request.ConfirmedFindings.Count > 0)
        {
            environment["CONFIRMED_FINDINGS"] = string.Join('\n', request.ConfirmedFindings.Select(GitleaksFingerprint));
        }

        if (request.Screenshots is { } screenshots)
        {
            environment["PROVIDER"] = screenshots.Provider switch
            {
                WorkerProvider.GitHub => "github",
                WorkerProvider.GitLab => "gitlab",
                _ => throw new UnreachableException($"Unknown provider: {screenshots.Provider}"),
            };
            environment["REPOSITORY_API_URL"] = screenshots.RepositoryApiUrl;
            environment["SCREENSHOTS"] = string.Join('\n', screenshots.Files.Select(file => file.Value));
        }

        WorkerContainerSpec spec = Build(HandOffVolume.ForRun(request.RunId), environment, "publish", request.Limits);
        return request.Screenshots is null
            ? spec
            : spec with
            {
                VolumeMounts =
                [
                    .. spec.VolumeMounts,
                    new VolumeMount(
                        WorkerVolumeNames.ScreenshotsVolumeName(request.IssueId.Value),
                        WorkerVolumeNames.ScreenshotsPublisherContainerPath),
                ],
            };
    }

    // gitleaks' own ignore-file form, so publisher.sh can pass the lines to --gitleaks-ignore-path unchanged.
    private static string GitleaksFingerprint(SecretFinding finding) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{finding.Commit.Value}:{finding.Path}:{finding.RuleId}:{finding.Line}");

    /// <summary>
    /// A probe needs no Hand-off volume and no run: one <c>ls-remote</c> under the same hardening as Prepare, with
    /// limits sized for it rather than for a run.
    /// </summary>
    public static WorkerContainerSpec ForProbe(HostProbeRequest request)
    {
        Dictionary<string, string> environment = new()
        {
            ["CLONE_URL"] = request.CloneUrl.ToString(),
            ["GIT_PAT"] = request.GitPat,
        };

        Dictionary<string, string> labels = new()
        {
            [TransientLabelKey] = "true",
        };

        return WorkerHardeningSpec.ApplyToPublisher(new(
            WorkerImageNames.PublisherImageName,
            environment,
            labels,
            ["probe"])
        {
            MemoryLimitMb = ProbeMemoryLimitMb,
            CpuLimit = ProbeCpuLimit,
            PidsLimit = ProbePidsLimit,
        });
    }

    /// <summary>
    /// A proxy-probe holds no token and needs no Hand-off volume: one unauthenticated request to
    /// <paramref name="proxyUrl"/> under the same hardening and limits as a host probe, with the worker's
    /// <paramref name="extraHostEntry"/> so it resolves the proxy's host as a worker does.
    /// </summary>
    public static WorkerContainerSpec ForProxyProbe(Uri proxyUrl, string extraHostEntry)
    {
        Dictionary<string, string> environment = new()
        {
            ["PROXY_URL"] = proxyUrl.AbsoluteUri,
        };

        Dictionary<string, string> labels = new()
        {
            [TransientLabelKey] = "true",
        };

        return WorkerHardeningSpec.ApplyToPublisher(new(
            WorkerImageNames.PublisherImageName,
            environment,
            labels,
            ["proxy-probe"])
        {
            MemoryLimitMb = ProbeMemoryLimitMb,
            CpuLimit = ProbeCpuLimit,
            PidsLimit = ProbePidsLimit,
            ExtraHosts = [extraHostEntry],
        });
    }

    /// <summary>
    /// A rebase is run-less, like a probe: no Hand-off volume and no run label, under the Publish limits because it
    /// fetches and rewrites a whole branch.
    /// </summary>
    public static WorkerContainerSpec ForRebase(RebaseRequest request)
    {
        Dictionary<string, string> environment = new()
        {
            ["CLONE_URL"] = request.CloneUrl.ToString(),
            ["GIT_PAT"] = request.GitPat,
            ["RUN_BRANCH"] = request.Branch.Value,
            ["AUTHOR_NAME"] = request.Identity.Name,
            ["AUTHOR_EMAIL"] = request.Identity.Email,
        };

        if (request.CheckOnly)
        {
            environment["REBASE_CHECK_ONLY"] = "1";
        }

        Dictionary<string, string> labels = new()
        {
            [TransientLabelKey] = "true",
        };

        return WorkerHardeningSpec.ApplyToPublisher(new(
            WorkerImageNames.PublisherImageName,
            environment,
            labels,
            ["rebase"])
        {
            MemoryLimitMb = request.Limits.MemoryLimitMb,
            CpuLimit = request.Limits.CpuLimit,
            PidsLimit = request.Limits.PidsLimit,
        });
    }

    /// <summary>
    /// A restore is run-less, like a rebase, under the Publish limits. Its request lines grow with the files a person
    /// allowed, so they travel as a file (ADR 0138) on an anonymous volume at the Hand-off path, which the read-only root
    /// filesystem accepts an upload to and which is removed with the container.
    /// </summary>
    public static WorkerContainerSpec ForRestore(RestoreRequest request)
    {
        Dictionary<string, string> environment = new()
        {
            ["CLONE_URL"] = request.CloneUrl.ToString(),
            ["GIT_PAT"] = request.GitPat,
            ["RUN_BRANCH"] = request.Branch.Value,
            ["EXPECTED_HEAD"] = request.ExpectedHead.Value,
            ["AUTHOR_NAME"] = request.Identity.Name,
            ["AUTHOR_EMAIL"] = request.Identity.Email,
        };

        Dictionary<string, string> labels = new()
        {
            [TransientLabelKey] = "true",
        };

        WorkerContainerSpec spec = WorkerHardeningSpec.ApplyToPublisher(new(
            WorkerImageNames.PublisherImageName,
            environment,
            labels,
            ["restore"])
        {
            MemoryLimitMb = request.Limits.MemoryLimitMb,
            CpuLimit = request.Limits.CpuLimit,
            PidsLimit = request.Limits.PidsLimit,
        });

        return spec with
        {
            ScratchVolumePaths = [.. spec.ScratchVolumePaths, WorkerVolumeNames.HandOffContainerPath],
            Files = RestoreFiles(request.Files),
        };
    }

    /// <summary>The path of the restore request inside the Publisher, one line per file.</summary>
    public const string RestoreRequestPath = WorkerVolumeNames.HandOffContainerPath + "/in/restore/files.tsv";

    // One "<blob>\t<sha256>\t<mode>\t<restored blob|none>\t<path>" line per file, path last: publisher.sh reads it so.
    private static List<ContainerFile> RestoreFiles(IReadOnlyList<RevertedFileRestoreFile> files)
    {
        string inputDirectory = $"{WorkerVolumeNames.HandOffContainerPath}/in";
        string content = string.Concat(files.Select(file =>
            $"{file.BlobId}\t{file.Sha256}\t{file.Mode}\t{file.RestoredBlobId ?? "none"}\t{file.Path}\n"));

        return
        [
            new ContainerFile.Directory(inputDirectory, PublisherUid, PublisherUid, DirectoryMode),
            new ContainerFile.Directory($"{inputDirectory}/restore", PublisherUid, PublisherUid, DirectoryMode),
            new ContainerFile.Regular(RestoreRequestPath, content, PublisherUid, PublisherUid, RestoreRequestFileMode),
        ];
    }

    private static WorkerContainerSpec Build(
        HandOffVolume handOff,
        Dictionary<string, string> environment,
        string mode,
        WorkerResourceLimitsSnapshot limits)
    {
        Dictionary<string, string> labels = new()
        {
            [RunIdLabelKey] = handOff.OwnerId.ToString(),
            [TransientLabelKey] = "true",
        };

        return WorkerHardeningSpec.ApplyToPublisher(new(
            WorkerImageNames.PublisherImageName,
            environment,
            labels,
            [mode])
        {
            MemoryLimitMb = limits.MemoryLimitMb,
            CpuLimit = limits.CpuLimit,
            PidsLimit = limits.PidsLimit,
            VolumeMounts = [new VolumeMount(handOff.Name, WorkerVolumeNames.HandOffContainerPath)],
        });
    }
}
