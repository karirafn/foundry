using System.Collections.Frozen;
using System.Reflection;
using System.Text.Json.Serialization;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.StateChanges;
using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Issues.Features.Metrics;

/// <summary>
/// The lifecycle states and the causes each state's <c>TransitionCause</c> can record, as the code declares them. A
/// cause is declared per state because a token such as <c>after_run</c> or <c>skipped</c> names a different thing on
/// each state that records it.
/// </summary>
internal static class DeclaredTransitionCauses
{
    public const string CompletedState = "completed";
    public const string ChecksPendingState = "checks_pending";
    public const string PassedCause = "passed";

    /// <summary>The <see cref="RevisionTrigger.Discriminator"/> of every revision trigger kind, in declaration order.</summary>
    public static IReadOnlyList<string> RevisionTriggerKinds { get; } =
    [
        .. typeof(RevisionTrigger)
            .GetCustomAttributes<JsonDerivedTypeAttribute>()
            .Select(attribute => (string)attribute.TypeDiscriminator!),
    ];

    /// <summary>The states a revision runs in; a row in one of them means new code was on its way.</summary>
    public static IReadOnlySet<string> RevisionStates { get; } =
        new[] { "revision_queued", "revision_blocked", "revision_in_progress" }.ToFrozenSet(StringComparer.Ordinal);

    public static IReadOnlyList<string> States { get; } =
        [.. IssueStateRegistry.Active.Concat(IssueStateRegistry.Resolved).Order(StringComparer.Ordinal)];

    private static readonly string[] ChecksOutcomes =
        ["passed", "none_detected", "unfinished", "still_failing", "infrastructure_failed", "unreadable"];

    private static readonly string[] ChecksPendingReasons =
    [
        ChecksPendingReason.AfterRunDiscriminator,
        ChecksPendingReason.HeadMovedDiscriminator,
        ChecksPendingReason.ChecksRerunDiscriminator,
        ChecksPendingReason.CatchUpDiscriminator,
        ChecksPendingReason.BeforeReadyDiscriminator,
    ];

    private static readonly string[] RebasePendingReasons =
    [
        RebasePendingReason.AfterRunDiscriminator,
        RebasePendingReason.CatchUpDiscriminator,
        RebasePendingReason.BeforeReadyDiscriminator,
    ];

    private static readonly string[] MergeOutcomes =
    [
        MergeOutcome.MergedDiscriminator,
        MergeOutcome.DisabledDiscriminator,
        MergeOutcome.SkippedDiscriminator,
    ];

    private static readonly string[] ReviewOutcomes = [ReviewOutcome.SkippedDiscriminator];

    private static readonly string[] BranchDivergenceReasons =
        [.. Enum.GetValues<BranchDivergenceReason>().Select(BranchDivergenceReasonTokens.ToToken)];

    private static readonly string[] FailureCategories =
    [
        FailureCategory.NonZeroExitToken,
        FailureCategory.TimedOutToken,
        FailureCategory.ContainerErrorToken,
        FailureCategory.UsageLimitedToken,
        FailureCategory.WorkerBootstrapFailedToken,
        FailureCategory.AuthInvalidToken,
        FailureCategory.ProviderErrorToken,
        FailureCategory.ProviderUnreachableToken,
        FailureCategory.FetchFailedToken,
        FailureCategory.AccessRefusedToken,
        FailureCategory.TokenRejectedToken,
        FailureCategory.PackageSourceUnreachableToken,
        FailureCategory.PackageRestoreFailedToken,
        FailureCategory.TransientApiErrorToken,
        FailureCategory.StartInterruptedToken,
        FailureCategory.AgentKilledToken,
        FailureCategory.HostInterruptedToken,
        FailureCategory.CreditsExhaustedToken,
        FailureCategory.ModelUnavailableToken,
        FailureCategory.PrClosedToken,
        FailureCategory.CancelledToken,
        FailureCategory.TurnLimitToken,
        FailureCategory.VerdictInvalidToken,
        FailureCategory.PublishFailedToken,
        FailureCategory.PublishExpiredToken,
        FailureCategory.RunDiscardedToken,
        FailureCategory.BlockerCycleToken,
        FailureCategory.BlockerLinkFailedToken,
        FailureCategory.IssueClosedToken,
        FailureCategory.RepositoryRemovedToken,
    ];

    /// <summary>Each state that records a cause, with the causes its <c>TransitionCause</c> can produce.</summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> CausesByState { get; } =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["checks_pending"] = ChecksPendingReasons,
            ["rebase_pending"] = RebasePendingReasons,
            ["review"] = [.. ReviewOutcomes, .. MergeOutcomes, .. ChecksOutcomes],
            ["mark_ready_pending"] = [.. ReviewOutcomes, .. MergeOutcomes, .. ChecksOutcomes],
            ["review_queued"] = ChecksOutcomes,
            ["review_in_progress"] = ChecksOutcomes,
            ["merge_pending"] = ChecksOutcomes,
            ["revision_queued"] = [.. RevisionTriggerKinds],
            ["revision_blocked"] = [.. RevisionTriggerKinds],
            ["revision_in_progress"] = [.. RevisionTriggerKinds],
            ["publish_failed"] = [.. RevisionTriggerKinds],
            ["publish_blocked"] = [.. RevisionTriggerKinds],
            ["branch_diverged"] = BranchDivergenceReasons,
            ["failed"] = FailureCategories,
            ["continuable_failed"] = FailureCategories,
            ["revision_failed"] = FailureCategories,
            ["review_failed"] = FailureCategories,
            ["triage_failed"] = FailureCategories,
        }.ToFrozenDictionary(
            entry => entry.Key,
            entry => (IReadOnlySet<string>)entry.Value.ToFrozenSet(StringComparer.Ordinal),
            StringComparer.Ordinal);

    /// <summary>Every declared pair as a <c>state:cause</c> token, ordered by state then cause.</summary>
    public static IReadOnlyList<string> Pairs { get; } =
    [
        .. CausesByState
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .SelectMany(entry => entry.Value.Order(StringComparer.Ordinal).Select(cause => PairToken(entry.Key, cause))),
    ];

    public static string PairToken(string state, string cause) => $"{state}:{cause}";

    public static bool IsRevisionTrigger(string? cause) => cause is not null && RevisionTriggerKinds.Contains(cause);
}
