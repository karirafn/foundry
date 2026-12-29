using System;
using System.Diagnostics;
using System.Text.Json.Serialization;

using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Workers.Domain.ValueObjects;

[JsonDerivedType(typeof(NonZeroExit), typeDiscriminator: FailureReason.NonZeroExitToken)]
[JsonDerivedType(typeof(TimedOut), typeDiscriminator: FailureReason.TimedOutToken)]
[JsonDerivedType(typeof(ContainerError), typeDiscriminator: FailureReason.ContainerErrorToken)]
[JsonDerivedType(typeof(UsageLimited), typeDiscriminator: FailureReason.UsageLimitedToken)]
[JsonDerivedType(typeof(WorkerBootstrapFailed), typeDiscriminator: FailureReason.WorkerBootstrapFailedToken)]
[JsonDerivedType(typeof(AuthInvalid), typeDiscriminator: FailureReason.AuthInvalidToken)]
[JsonDerivedType(typeof(ProviderError), typeDiscriminator: FailureReason.ProviderErrorToken)]
[JsonDerivedType(typeof(ProviderUnreachable), typeDiscriminator: FailureReason.ProviderUnreachableToken)]
[JsonDerivedType(typeof(FetchFailed), typeDiscriminator: FailureReason.FetchFailedToken)]
[JsonDerivedType(typeof(AccessRefused), typeDiscriminator: FailureReason.AccessRefusedToken)]
[JsonDerivedType(typeof(TokenRejected), typeDiscriminator: FailureReason.TokenRejectedToken)]
[JsonDerivedType(typeof(PackageSourceUnreachable), typeDiscriminator: FailureReason.PackageSourceUnreachableToken)]
[JsonDerivedType(typeof(PackageRestoreFailed), typeDiscriminator: FailureReason.PackageRestoreFailedToken)]
[JsonDerivedType(typeof(TransientApiError), typeDiscriminator: FailureReason.TransientApiErrorToken)]
[JsonDerivedType(typeof(StartInterrupted), typeDiscriminator: FailureReason.StartInterruptedToken)]
[JsonDerivedType(typeof(AgentKilled), typeDiscriminator: FailureReason.AgentKilledToken)]
[JsonDerivedType(typeof(HostInterrupted), typeDiscriminator: FailureReason.HostInterruptedToken)]
[JsonDerivedType(typeof(CreditsExhausted), typeDiscriminator: FailureReason.CreditsExhaustedToken)]
[JsonDerivedType(typeof(ModelUnavailable), typeDiscriminator: FailureReason.ModelUnavailableToken)]
[JsonDerivedType(typeof(Cancelled), typeDiscriminator: FailureReason.CancelledToken)]
[JsonDerivedType(typeof(TurnLimitReached), typeDiscriminator: FailureReason.TurnLimitToken)]
[JsonDerivedType(typeof(VerdictInvalid), typeDiscriminator: FailureReason.VerdictInvalidToken)]
[JsonDerivedType(typeof(PublishFailed), typeDiscriminator: FailureReason.PublishFailedToken)]
[JsonDerivedType(typeof(PublishExpired), typeDiscriminator: FailureReason.PublishExpiredToken)]
[JsonDerivedType(typeof(RunDiscarded), typeDiscriminator: FailureReason.RunDiscardedToken)]
[JsonDerivedType(typeof(IssueClosed), typeDiscriminator: FailureReason.IssueClosedToken)]
[JsonDerivedType(typeof(RepositoryRemoved), typeDiscriminator: FailureReason.RepositoryRemovedToken)]
public abstract record FailureReason
{
    public const string NonZeroExitToken = FailureCategory.NonZeroExitToken;
    public const string TimedOutToken = FailureCategory.TimedOutToken;
    public const string ContainerErrorToken = FailureCategory.ContainerErrorToken;
    public const string UsageLimitedToken = FailureCategory.UsageLimitedToken;
    public const string WorkerBootstrapFailedToken = FailureCategory.WorkerBootstrapFailedToken;
    public const string AuthInvalidToken = FailureCategory.AuthInvalidToken;
    public const string ProviderErrorToken = FailureCategory.ProviderErrorToken;
    public const string ProviderUnreachableToken = FailureCategory.ProviderUnreachableToken;
    public const string FetchFailedToken = FailureCategory.FetchFailedToken;
    public const string AccessRefusedToken = FailureCategory.AccessRefusedToken;
    public const string TokenRejectedToken = FailureCategory.TokenRejectedToken;
    public const string PackageSourceUnreachableToken = FailureCategory.PackageSourceUnreachableToken;
    public const string PackageRestoreFailedToken = FailureCategory.PackageRestoreFailedToken;
    public const string TransientApiErrorToken = FailureCategory.TransientApiErrorToken;
    public const string StartInterruptedToken = FailureCategory.StartInterruptedToken;
    public const string AgentKilledToken = FailureCategory.AgentKilledToken;
    public const string HostInterruptedToken = FailureCategory.HostInterruptedToken;
    public const string CreditsExhaustedToken = FailureCategory.CreditsExhaustedToken;
    public const string ModelUnavailableToken = FailureCategory.ModelUnavailableToken;
    public const string CancelledToken = FailureCategory.CancelledToken;
    public const string TurnLimitToken = FailureCategory.TurnLimitToken;
    public const string VerdictInvalidToken = FailureCategory.VerdictInvalidToken;
    public const string PublishFailedToken = FailureCategory.PublishFailedToken;
    public const string PublishExpiredToken = FailureCategory.PublishExpiredToken;
    public const string RunDiscardedToken = FailureCategory.RunDiscardedToken;
    public const string IssueClosedToken = FailureCategory.IssueClosedToken;
    public const string RepositoryRemovedToken = FailureCategory.RepositoryRemovedToken;

    private FailureReason()
    {
    }

    public string CategoryToken => this switch
    {
        NonZeroExit => NonZeroExitToken,
        TimedOut => TimedOutToken,
        ContainerError => ContainerErrorToken,
        UsageLimited => UsageLimitedToken,
        WorkerBootstrapFailed => WorkerBootstrapFailedToken,
        AuthInvalid => AuthInvalidToken,
        ProviderError => ProviderErrorToken,
        ProviderUnreachable => ProviderUnreachableToken,
        FetchFailed => FetchFailedToken,
        AccessRefused => AccessRefusedToken,
        TokenRejected => TokenRejectedToken,
        PackageSourceUnreachable => PackageSourceUnreachableToken,
        PackageRestoreFailed => PackageRestoreFailedToken,
        TransientApiError => TransientApiErrorToken,
        StartInterrupted => StartInterruptedToken,
        AgentKilled => AgentKilledToken,
        HostInterrupted => HostInterruptedToken,
        CreditsExhausted => CreditsExhaustedToken,
        ModelUnavailable => ModelUnavailableToken,
        Cancelled => CancelledToken,
        TurnLimitReached => TurnLimitToken,
        VerdictInvalid => VerdictInvalidToken,
        PublishFailed => PublishFailedToken,
        PublishExpired => PublishExpiredToken,
        RunDiscarded => RunDiscardedToken,
        IssueClosed => IssueClosedToken,
        RepositoryRemoved => RepositoryRemovedToken,
        _ => throw new UnreachableException($"Unknown {nameof(FailureReason)} variant: {GetType().Name}"),
    };

    public string Summary => this switch
    {
        NonZeroExit { Detail: null } nonZeroExit => $"Non-zero exit code: {nonZeroExit.ExitCode}",
        NonZeroExit nonZeroExit => $"Non-zero exit code: {nonZeroExit.ExitCode}: {nonZeroExit.Detail}",
        TimedOut => "Worker run timed out",
        ContainerError containerError => $"Container error: {containerError.Message}",
        UsageLimited => "Usage limit reached",
        WorkerBootstrapFailed bootstrapFailed => $"Worker bootstrap failed: {bootstrapFailed.Detail}",
        AuthInvalid => "Worker authentication failed",
        ProviderError providerError => providerError.Message,
        ProviderUnreachable providerUnreachable => $"Could not reach the git provider: {providerUnreachable.Detail}",
        FetchFailed fetchFailed => $"Fetching the repository failed: {fetchFailed.Detail}",
        AccessRefused accessRefused => $"The provider refused the account token: {accessRefused.Detail}",
        TokenRejected tokenRejected => $"The provider rejected the account token: {tokenRejected.Detail}",
        PackageSourceUnreachable packageSourceUnreachable => $"Could not reach the package proxy: {packageSourceUnreachable.Detail}",
        PackageRestoreFailed packageRestoreFailed => $"Could not restore packages: {packageRestoreFailed.Detail}",
        TransientApiError => "Transient Anthropic API fault",
        StartInterrupted startInterrupted => startInterrupted.Message,
        AgentKilled agentKilled => $"Worker's agent was killed by signal {agentKilled.Signal} from inside the container",
        HostInterrupted => "The host or Docker stopped while the run was in progress",
        CreditsExhausted => "Credits exhausted",
        ModelUnavailable { Demand: { } demand } modelUnavailable =>
            $"The selected model is unavailable to this account. Pick another model in the '{modelUnavailable.Role}' worker role's '{TierSettingName(demand)}' setting",
        ModelUnavailable modelUnavailable =>
            $"The selected model is unavailable to this account. Pick another model in the '{modelUnavailable.Role}' worker role's model setting",
        Cancelled => "Worker run cancelled",
        TurnLimitReached => "Reached the turn limit before finishing. Split the issue into smaller issues, then retry.",
        VerdictInvalid verdictInvalid => verdictInvalid.Detail,
        PublishFailed publishFailed => $"Publishing the run's commits failed: {publishFailed.Detail}",
        PublishExpired => "The run's unpublished commits were discarded: they were not published within the Hand-off volume's time to live",
        RunDiscarded => "The run was discarded: its unpublished commits were deleted and nothing was pushed",
        IssueClosed =>
            "The issue was closed on the provider before the run's work was published: its unpublished commits were deleted and nothing was pushed",
        RepositoryRemoved => "The run was discarded because its repository was removed from Foundry: nothing was pushed",
        _ => throw new UnreachableException($"Unknown {nameof(FailureReason)} variant: {GetType().Name}"),
    };

    // The section titles the dashboard gives the implement role's Tier Model settings.
    private static string TierSettingName(ImplementDemand demand) =>
        demand == ImplementDemand.Routine ? "Routine model" : "Demanding model";

    /// <summary>
    /// The container exited non-zero. <see cref="Detail"/> carries what the CLI reported in an <c>is_error</c>
    /// result line, so the failure names its cause; reasons persisted before it existed have none.
    /// </summary>
    public sealed record NonZeroExit(int ExitCode, string? Detail = null) : FailureReason;

    public sealed record TimedOut : FailureReason;

    public sealed record ContainerError(string Message) : FailureReason;

    public sealed record UsageLimited(DateTimeOffset ResetsAt) : FailureReason;

    public sealed record WorkerBootstrapFailed(string Detail) : FailureReason;

    public sealed record AuthInvalid : FailureReason;

    public sealed record ProviderError(string Message) : FailureReason;

    /// <summary>
    /// The Publisher could not reach the git provider (a DNS failure, a refused or timed-out connection, HTTP 429 or 5xx)
    /// on any of its attempts. <see cref="Detail"/> carries git's last error, redacted.
    /// </summary>
    public sealed record ProviderUnreachable(string Detail) : FailureReason;

    /// <summary>
    /// The Publisher reached the git provider, but its ls-remote or fetch failed transiently on every attempt (a
    /// truncated pack, an early EOF). <see cref="Detail"/> carries git's last error, redacted.
    /// </summary>
    public sealed record FetchFailed(string Detail) : FailureReason;

    /// <summary>
    /// The git provider refused the account token access to the repository during Prepare (HTTP 403, or a 404 hiding a
    /// repository the token cannot see), so the Publisher stopped without retrying. <see cref="Detail"/> carries the
    /// failed step and git's last error, redacted.
    /// </summary>
    public sealed record AccessRefused(string Detail) : FailureReason;

    /// <summary>
    /// The git provider rejected the account token during Prepare (HTTP 401, or git finding no credentials), so the
    /// Publisher stopped without retrying. <see cref="Detail"/> carries the failed step and git's last error, redacted.
    /// </summary>
    public sealed record TokenRejected(string Detail) : FailureReason;

    /// <summary>
    /// The worker's entrypoint got no HTTP response from the Package Source Proxy before its agent started (ADR 0112),
    /// so the run could never have restored its packages. <see cref="Detail"/> carries the entrypoint's line, redacted.
    /// </summary>
    public sealed record PackageSourceUnreachable(string Detail) : FailureReason;

    /// <summary>
    /// The worker's entrypoint could not restore the packages of a repository that declares Package Sources, so the run
    /// failed before its agent started. <see cref="Detail"/> names the restore target and its first error line, redacted.
    /// </summary>
    public sealed record PackageRestoreFailed(string Detail) : FailureReason;

    public sealed record TransientApiError : FailureReason;

    /// <summary>
    /// The stale-start sweep failed a <c>StartingRun</c> that nobody owns any more (a host restart, a starter exception,
    /// or the start deadline).
    /// </summary>
    public sealed record StartInterrupted(string Message) : FailureReason;

    /// <summary>
    /// The run's Claude process died of <see cref="Signal"/>, sent from inside the container: neither the kernel OOM
    /// killer nor a container stop.
    /// </summary>
    public sealed record AgentKilled(int Signal) : FailureReason;

    /// <summary>
    /// The host or the Docker daemon stopped under the running worker: its container exited 255, was not OOM-killed,
    /// and its log holds no <c>FOUNDRY_ENTRYPOINT_END</c> line, so the entrypoint did not end by itself.
    /// </summary>
    public sealed record HostInterrupted : FailureReason;

    public sealed record CreditsExhausted : FailureReason;

    /// <summary>
    /// The CLI rejected the run's model on its first request ("There's an issue with the selected model"). The model
    /// comes from the role's model setting, so <see cref="Role"/> names the setting to change.
    /// </summary>
    /// <summary>
    /// The run's model is unavailable to the account. <see cref="Demand"/> is the Implement Demand whose Tier Model an
    /// implement run used, so the summary names that setting; <see langword="null"/> for triage and review, and for reasons
    /// stored before it was kept.
    /// </summary>
    public sealed record ModelUnavailable(string Role, ImplementDemand? Demand = null) : FailureReason;

    /// <summary>
    /// A user cancelled the run from the dashboard; the container was stopped.
    /// </summary>
    public sealed record Cancelled : FailureReason;

    /// <summary>
    /// The CLI exhausted its <c>--max-turns</c> budget before finishing. The fix is to split the issue, so retry
    /// stays manual rather than repeating a full run's cost.
    /// </summary>
    public sealed record TurnLimitReached : FailureReason;

    /// <summary>
    /// A run whose role decides by its verdict (ADR 0094) exited 0 without a usable one: the verdict was missing from
    /// its output or failed the role's schema. A step failure, never a fallback to facts.
    /// </summary>
    public sealed record VerdictInvalid(string Detail) : FailureReason
    {
        public const string MissingDetail = "Verdict missing from output";

        public const string InvalidDetail = "Verdict failed the role's schema";

        public const string NoSuppliedSetDetail = "Blocked verdict cannot be checked: the run recorded no supplied open issues";

        public static VerdictInvalid BlockerNotSupplied(int issueNumber) =>
            new($"Blocked verdict names issue #{issueNumber}, which is not an open issue supplied to the run");

        public static VerdictInvalid BlockersExceedCap(int maxBlockers) =>
            new($"Blocked verdict names more than {maxBlockers} blockers");

        public static VerdictInvalid BlockerReasonTooLong(int issueNumber, int maxLength) =>
            new($"Blocked verdict's reason for issue #{issueNumber} is longer than {maxLength} characters");

        public static VerdictInvalid BlockerDuplicated(int issueNumber) =>
            new($"Blocked verdict names issue #{issueNumber} more than once");
    }

    /// <summary>
    /// Publishing the run's commits failed (ADR 0100), permanently or after every retry. The run keeps its Hand-off
    /// volume, so Retry publish can run it again.
    /// </summary>
    public sealed record PublishFailed(string Detail) : FailureReason;

    /// <summary>The run's Hand-off volume reached its time to live before its commits were published.</summary>
    public sealed record PublishExpired : FailureReason;

    /// <summary>An operator discarded a run holding unpublished work: its commits were deleted and nothing was pushed.</summary>
    public sealed record RunDiscarded : FailureReason;

    /// <summary>
    /// The run's issue was closed on the provider while its work waited unpublished (#909): the work can never be
    /// published, so its commits were deleted and nothing was pushed.
    /// </summary>
    public sealed record IssueClosed : FailureReason;

    /// <summary>
    /// The run's repository was removed from Foundry while its work waited unpublished (ADR 0117): the work can never be
    /// published, so its commits were deleted and nothing was pushed.
    /// </summary>
    public sealed record RepositoryRemoved : FailureReason;
}
