using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

using Docker.DotNet;
using Docker.DotNet.Models;

using Foundry.Modules.Credentials.Domain.ValueObjects;
using Foundry.Modules.Credentials.Features.CreditProbe;
using Foundry.Modules.Credentials.Features.Login;
using Foundry.Modules.Credentials.Features.SessionCheck;
using Foundry.Modules.Credentials.Features.Usage;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.Modules.Credentials.Infrastructure.Orchestration;

/// <summary>
/// Docker implementation of <see cref="ICredentialsOrchestrator"/>: manages
/// the login container lifecycle, OAuth code delivery, credential volume auth
/// status, and onboarding seed operations.
/// </summary>
internal sealed class CredentialsOrchestrator(IDockerContainerRuntime runtime) : ICredentialsOrchestrator
{
    private const string LoginLabelKey = "foundry.login";
    private const string ManagedLabelKey = "foundry.managed";
    private const int DockerErrorMessageMaxLength = 500;
    private const int AuthStatusOutputMaxBytes = 16_384;
    private const int ProbeLogMaxLength = 65_536;
    private const int SessionRefreshTimeoutSeconds = 20;

    public async Task<Result<string>> StartLoginContainerAsync(
        LoginContainerSpec spec,
        CancellationToken cancellationToken)
    {
        try
        {
            string fifoPath = LoginExecCommand.FifoPath;
            string sleepPidPath = LoginExecCommand.SleepPidPath;
            string bootstrapCmd =
                $"mkfifo {fifoPath}; sleep {spec.TimeoutSeconds} > {fifoPath} & echo $! > {sleepPidPath}; timeout -k 10 {spec.TimeoutSeconds} claude auth login --claudeai < {fifoPath}";

            CreateContainerParameters createParams = new()
            {
                Image = WorkerImageNames.LoginImageName,
                Cmd = ["sh", "-c", bootstrapCmd],
                Env = [$"{CredentialVolumeConstants.ConfigDirEnvVar}={CredentialVolumeConstants.ContainerPath}"],
                Tty = false,
                AttachStdout = true,
                AttachStderr = true,
                WorkingDir = OnboardingSeed.DefaultWorkDir,
                Labels = new Dictionary<string, string>
                {
                    [LoginLabelKey] = "true",
                    [ManagedLabelKey] = "true",
                    [ContainerLabelConstants.TransientLabelKey] = ContainerLabelConstants.TransientLabelValue,
                    [ContainerLabelConstants.RoleLabelKey] = ContainerLabelConstants.RoleLogin,
                },
                HostConfig = new HostConfig
                {
                    AutoRemove = true,
                    Mounts =
                    [
                        new Mount
                        {
                            Type = "volume",
                            Source = CredentialVolumeConstants.VolumeName,
                            Target = CredentialVolumeConstants.ContainerPath,
                            ReadOnly = false,
                        },
                    ],
                },
            };

            string containerId = await runtime.CreateAndStartAsync(createParams, cancellationToken);
            return Result<string>.Ok(containerId);
        }
        catch (DockerApiException ex)
        {
            string redacted = SecretRedactor.Redact(ex.Message);
            string message = redacted.Length > DockerErrorMessageMaxLength
                ? redacted[..DockerErrorMessageMaxLength]
                : redacted;
            return Result<string>.Fail(new Error("Docker.LoginStartFailed", message));
        }
    }

    public async Task DeliverLoginCodeAsync(
        string containerId,
        LoginCode code,
        CancellationToken cancellationToken)
    {
        LoginExecCommand cmd = LoginExecCommand.ForCode();

        await runtime.ExecAsync(
            containerId,
            cmd.Argv,
            [$"C={code.Value}"],
            cancellationToken);
    }

    public async Task<Result<AccountIdentity>> GetCredentialVolumeAuthStatusAsync(CancellationToken cancellationToken)
    {
        string helperId = await StartCredentialHelperContainerAsync(cancellationToken);

        try
        {
            return await GetAuthStatusAsync(helperId, cancellationToken);
        }
        finally
        {
            await StopAndRemoveAsync(helperId, cancellationToken);
        }
    }

    public async IAsyncEnumerable<string> StreamLogsAsync(
        string containerId,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (string line in runtime.StreamLogsAsync(containerId, cancellationToken)
            .WithCancellation(cancellationToken))
        {
            yield return SecretRedactor.Redact(line);
        }
    }

    public async Task StopContainerAsync(string containerId, CancellationToken cancellationToken)
    {
        await runtime.StopAsync(containerId, 10, cancellationToken);
    }

    public async Task RemoveContainerAsync(string containerId, CancellationToken cancellationToken)
    {
        await runtime.RemoveAsync(containerId, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> ListTransientContainersAsync(CancellationToken cancellationToken)
    {
        ContainersListParameters parameters = new()
        {
            All = true,
            Filters = new Dictionary<string, IDictionary<string, bool>>
            {
                ["label"] = new Dictionary<string, bool>
                {
                    [$"{ContainerLabelConstants.TransientLabelKey}={ContainerLabelConstants.TransientLabelValue}"] = true,
                },
            },
        };

        IList<ContainerListResponse> containers = await runtime.ListAsync(parameters, cancellationToken);

        List<string> results = [];

        foreach (ContainerListResponse container in containers)
        {
            results.Add(container.ID);
        }

        return results;
    }

    public async Task<IReadOnlyList<string>> ListExitedTransientContainersAsync(
        DateTimeOffset createdBefore,
        CancellationToken cancellationToken)
    {
        ContainersListParameters parameters = new()
        {
            All = true,
            Filters = new Dictionary<string, IDictionary<string, bool>>
            {
                ["label"] = new Dictionary<string, bool>
                {
                    [$"{ContainerLabelConstants.TransientLabelKey}={ContainerLabelConstants.TransientLabelValue}"] = true,
                },
            },
        };

        IList<ContainerListResponse> containers = await runtime.ListAsync(parameters, cancellationToken);

        List<string> results = [];

        foreach (ContainerListResponse container in containers)
        {
            if (container.State != "running" && AsUtc(container.Created) < createdBefore)
            {
                results.Add(container.ID);
            }
        }

        return results;
    }

    // Docker reports creation as Unix seconds, so a time with no stated kind is UTC; treating it
    // as local would shift every container's age by the host's offset.
    private static DateTimeOffset AsUtc(DateTime created) =>
        created.Kind == DateTimeKind.Local
            ? new DateTimeOffset(created.ToUniversalTime(), TimeSpan.Zero)
            : new DateTimeOffset(DateTime.SpecifyKind(created, DateTimeKind.Utc), TimeSpan.Zero);

    public async Task<Result<string>> RunCreditProbeAsync(
        CreditProbeSpec spec,
        CancellationToken cancellationToken)
    {
        try
        {
            List<string> env = [];
            List<Mount> mounts = [];

            if (spec.AuthMode is AuthMode.OAuth)
            {
                env.Add($"{CredentialVolumeConstants.ConfigDirEnvVar}={CredentialVolumeConstants.ContainerPath}");
                mounts.Add(new Mount
                {
                    Type = "volume",
                    Source = CredentialVolumeConstants.VolumeName,
                    Target = CredentialVolumeConstants.ContainerPath,
                    // Read-write mount, matching workers: the CLI may refresh an expired access
                    // token during the probe, and a read-only mount cannot persist the rotated
                    // refresh token, leaving a dead token on the volume for the next worker.
                    ReadOnly = false,
                });
            }
            else if (spec.AuthMode is AuthMode.ApiKey { Credential: ApiKeyCredential.Present apiKeyPresent })
            {
                env.Add($"ANTHROPIC_API_KEY={apiKeyPresent.Value}");
            }

            CreateContainerParameters createParams = new()
            {
                Image = WorkerImageNames.LoginImageName,
                Cmd =
                [
                    "timeout",
                    spec.TimeoutSeconds.ToString(CultureInfo.InvariantCulture),
                    "claude",
                    "-p",
                    spec.Prompt,
                    "--output-format",
                    "stream-json",
                    "--verbose",
                ],
                Env = env,
                Labels = new Dictionary<string, string>
                {
                    [ContainerLabelConstants.TransientLabelKey] = ContainerLabelConstants.TransientLabelValue,
                    [ContainerLabelConstants.RoleLabelKey] = ContainerLabelConstants.RoleCreditProbe,
                },
                HostConfig = new HostConfig
                {
                    AutoRemove = true,
                    Mounts = mounts.Count > 0 ? mounts : null,
                },
            };

            string containerId = await runtime.CreateAndStartAsync(createParams, cancellationToken);

            // Keep the tail: the stream-json result line is the last line, so the head must not win.
            Queue<string> tail = new();
            int tailLength = 0;
            int separatorLength = Environment.NewLine.Length;

            await foreach (string line in runtime.StreamLogsAsync(containerId, cancellationToken))
            {
                string redacted = SecretRedactor.Redact(line);
                if (redacted.Length > ProbeLogMaxLength)
                {
                    redacted = redacted[^ProbeLogMaxLength..];
                }

                tail.Enqueue(redacted);
                tailLength += redacted.Length + separatorLength;

                while (tailLength - separatorLength > ProbeLogMaxLength)
                {
                    tailLength -= tail.Dequeue().Length + separatorLength;
                }
            }

            return Result<string>.Ok(string.Join(Environment.NewLine, tail));
        }
        catch (DockerApiException ex)
        {
            string redacted = SecretRedactor.Redact(ex.Message);
            string message = redacted.Length > DockerErrorMessageMaxLength
                ? redacted[..DockerErrorMessageMaxLength]
                : redacted;
            return Result<string>.Fail(new Error("Docker.CreditProbeStartFailed", message));
        }
    }

    public async Task<Result<string>> RunUsageReportAsync(
        UsageReportSpec spec,
        CancellationToken cancellationToken)
    {
        try
        {
            // The usage container mounts the credential volume read-write, unlike the credit probe's
            // read-only mount. The CLI may refresh an expired access token during the usage
            // command, and a read-only mount cannot persist the rotated refresh token — leaving a
            // dead token on the volume that causes every subsequent OAuth operation to fail.
            CreateContainerParameters createParams = new()
            {
                Image = WorkerImageNames.LoginImageName,
                Cmd = BuildUsageCommand(spec),
                Env = [$"{CredentialVolumeConstants.ConfigDirEnvVar}={CredentialVolumeConstants.ContainerPath}"],
                Labels = new Dictionary<string, string>
                {
                    [ContainerLabelConstants.TransientLabelKey] = ContainerLabelConstants.TransientLabelValue,
                    [ContainerLabelConstants.RoleLabelKey] = ContainerLabelConstants.RoleUsage,
                },
                HostConfig = new HostConfig
                {
                    AutoRemove = true,
                    Mounts =
                    [
                        new Mount
                        {
                            Type = "volume",
                            Source = CredentialVolumeConstants.VolumeName,
                            Target = CredentialVolumeConstants.ContainerPath,
                            // Read-write mount: the CLI may refresh an expired access token during
                            // the command, and a read-only mount cannot persist the rotated
                            // refresh token, leaving a dead token on the volume.
                            ReadOnly = false,
                        },
                    ],
                },
            };

            string containerId = await runtime.CreateAndStartAsync(createParams, cancellationToken);

            StringBuilder logs = new();

            await foreach (string line in runtime.StreamLogsAsync(containerId, cancellationToken))
            {
                if (logs.Length >= ProbeLogMaxLength)
                {
                    break;
                }

                if (logs.Length > 0)
                {
                    logs.AppendLine();
                }

                int remaining = ProbeLogMaxLength - logs.Length;
                if (remaining <= 0)
                {
                    break;
                }

                // StreamLogsAsync requests Docker timestamps; strip the prefix so the parser sees
                // the raw stream-json lines the CLI wrote.
                string redacted = SecretRedactor.Redact(DockerLogLine.StripTimestamp(line));
                logs.Append(redacted.Length > remaining ? redacted[..remaining] : redacted);
            }

            return Result<string>.Ok(logs.ToString());
        }
        catch (DockerApiException ex)
        {
            string redacted = SecretRedactor.Redact(ex.Message);
            string message = redacted.Length > DockerErrorMessageMaxLength
                ? redacted[..DockerErrorMessageMaxLength]
                : redacted;
            return Result<string>.Fail(new Error("Docker.UsageReportStartFailed", message));
        }
    }

    /// <summary>
    /// Builds the direct argv (no shell — a shell would rewrite or interpret the slash command) for the
    /// usage container, wrapped in <c>timeout</c> so a hung CLI cannot hold the poll.
    /// </summary>
    private static List<string> BuildUsageCommand(UsageReportSpec spec)
    {
        List<string> cmd = ["timeout", spec.TimeoutSeconds.ToString(CultureInfo.InvariantCulture), "claude", "-p"];

        if (spec.Command == UsageReportCommand.ProbeTurn)
        {
            // --max-turns 1 keeps the probe to one exchange so no tool use can follow.
            cmd.AddRange([UsageReportSpec.ProbePrompt, "--max-turns", "1"]);
        }
        else
        {
            cmd.Add(UsageReportSpec.UsageSlashCommand);
        }

        cmd.AddRange(["--output-format", "stream-json", "--verbose"]);
        return cmd;
    }

    public async Task<Result<OAuthSessionStatus>> CheckOAuthSessionAsync(CancellationToken cancellationToken)
    {
        try
        {
            string? json = await ReadCredentialFileRefreshingAsync(cancellationToken);
            return OAuthCredentialFile.Classify(json, DateTimeOffset.UtcNow);
        }
        catch (DockerApiException ex)
        {
            return Result<OAuthSessionStatus>.Fail(new Error("Docker.SessionCheckFailed", RedactDockerMessage(ex)));
        }
    }

    public async Task<Result<string>> ReadOAuthAccessTokenAsync(CancellationToken cancellationToken)
    {
        try
        {
            string? json = await ReadCredentialFileRefreshingAsync(cancellationToken);
            DateTimeOffset now = DateTimeOffset.UtcNow;

            if (OAuthCredentialFile.ReadActiveAccessToken(json, now) is { } token)
            {
                return token;
            }

            OAuthSessionStatus status = OAuthCredentialFile.Classify(json, now);
            return Result<string>.Fail(new Error(
                "Credentials.OAuthTokenUnavailable",
                $"No usable Claude OAuth access token is stored (session: {status.GetType().Name}). Sign in again in Settings."));
        }
        catch (DockerApiException ex)
        {
            return Result<string>.Fail(new Error("Docker.CredentialReadFailed", RedactDockerMessage(ex)));
        }
    }

    /// <summary>
    /// Reads <c>.credentials.json</c> from the credential volume. When the access token has expired, lets the CLI
    /// refresh it, exactly as a worker would: `claude auth status` refreshes an expired token under the shared
    /// .storage-write lock and persists the rotated refresh token to the volume. On invalid_grant the CLI clears
    /// the stored tokens; on a network error it leaves the file untouched. The exit code and stdout carry neither
    /// signal, so the file is read again instead.
    /// </summary>
    private async Task<string?> ReadCredentialFileRefreshingAsync(CancellationToken cancellationToken)
    {
        string credentialsPath = $"{CredentialVolumeConstants.ContainerPath}/{OAuthCredentialFile.FileName}";
        string helperId = await StartCredentialHelperContainerAsync(cancellationToken);

        try
        {
            string? json = await runtime.ReadFileAsync(helperId, credentialsPath, cancellationToken);

            if (OAuthCredentialFile.Classify(json, DateTimeOffset.UtcNow) is not OAuthSessionStatus.Expired)
            {
                return json;
            }

            await runtime.ExecCaptureStdoutAsync(
                helperId,
                [
                    "timeout",
                    SessionRefreshTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
                    "claude",
                    "auth",
                    "status",
                    "--json",
                ],
                [],
                AuthStatusOutputMaxBytes,
                cancellationToken);

            return await runtime.ReadFileAsync(helperId, credentialsPath, cancellationToken);
        }
        finally
        {
            await StopAndRemoveAsync(helperId, cancellationToken);
        }
    }

    private static string RedactDockerMessage(DockerApiException ex)
    {
        string redacted = SecretRedactor.Redact(ex.Message);
        return redacted.Length > DockerErrorMessageMaxLength
            ? redacted[..DockerErrorMessageMaxLength]
            : redacted;
    }

    public async Task SeedOnboardingAsync(CancellationToken cancellationToken)
    {
        string configPath = $"{CredentialVolumeConstants.ContainerPath}/.claude.json";

        string helperId = await StartCredentialHelperContainerAsync(cancellationToken);

        try
        {
            string? existingJson = await runtime.ReadFileAsync(helperId, configPath, cancellationToken);
            string mergedJson = OnboardingSeed.Merge(existingJson, OnboardingSeed.DefaultWorkDir);
            await runtime.WriteFileAsync(helperId, configPath, mergedJson, cancellationToken);
        }
        finally
        {
            await StopAndRemoveAsync(helperId, cancellationToken);
        }
    }

    public async Task EnsureCredentialVolumeAsync(CancellationToken cancellationToken)
    {
        await runtime.CreateVolumeAsync(
            new VolumesCreateParameters
            {
                Name = CredentialVolumeConstants.VolumeName,
                Labels = new Dictionary<string, string>
                {
                    [ManagedLabelKey] = "true",
                },
            },
            cancellationToken);
    }

    private async Task<Result<AccountIdentity>> GetAuthStatusAsync(
        string containerId,
        CancellationToken cancellationToken)
    {
        string json = await runtime.ExecCaptureStdoutAsync(
            containerId,
            ["claude", "auth", "status", "--json"],
            [],
            AuthStatusOutputMaxBytes,
            cancellationToken);

        return AccountIdentity.Parse(json);
    }

    private async Task<string> StartCredentialHelperContainerAsync(CancellationToken cancellationToken)
    {
        CreateContainerParameters createParams = new()
        {
            Image = WorkerImageNames.LoginImageName,
            Cmd = ["sh", "-c", "sleep 30"],
            Env = [$"{CredentialVolumeConstants.ConfigDirEnvVar}={CredentialVolumeConstants.ContainerPath}"],
            Labels = new Dictionary<string, string>
            {
                [ContainerLabelConstants.TransientLabelKey] = ContainerLabelConstants.TransientLabelValue,
                [ContainerLabelConstants.RoleLabelKey] = ContainerLabelConstants.RoleCredentialHelper,
            },
            HostConfig = new HostConfig
            {
                AutoRemove = true,
                Mounts =
                [
                    new Mount
                    {
                        Type = "volume",
                        Source = CredentialVolumeConstants.VolumeName,
                        Target = CredentialVolumeConstants.ContainerPath,
                        // Read-write mount: `claude auth status` refreshes an expired access token
                        // and writes the result back, and onboarding seeding writes .claude.json; a
                        // read-only mount cannot persist the rotated refresh token, leaving a dead
                        // token on the volume.
                        ReadOnly = false,
                    },
                ],
            },
        };

        return await runtime.CreateAndStartAsync(createParams, cancellationToken);
    }

    private async Task StopAndRemoveAsync(string containerId, CancellationToken cancellationToken)
    {
        await runtime.StopAsync(containerId, 10, cancellationToken);
        await runtime.RemoveAsync(containerId, cancellationToken);
    }
}
