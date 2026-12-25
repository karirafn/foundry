using System.Collections.Frozen;

namespace Foundry.Modules.Monitoring.Features.Webhooks.Nudges;

/// <summary>
/// The pass that detects the provider-issue closure of each issue state a closure completes, keyed by the state's wire name.
/// </summary>
internal static class ClosureNudges
{
    // A new state whose IssueClosedReaction is Complete must be added here, or its closure waits for the backstop poll;
    // ClosureNudgesTests fails until it is.
    internal static IReadOnlyDictionary<string, NudgePass> ByState { get; } = new Dictionary<string, NudgePass>
    {
        ["review"] = NudgePass.Review,
        ["review_queued"] = NudgePass.Review,
        ["review_in_progress"] = NudgePass.Review,
        ["review_failed"] = NudgePass.Review,

        // A mark-ready-pending issue goes on to review within seconds, where the review pass reads its closure.
        ["mark_ready_pending"] = NudgePass.Review,
        ["checks_pending"] = NudgePass.Checks,
        ["rebase_pending"] = NudgePass.Rebase,
        ["merge_pending"] = NudgePass.Merge,
        ["awaiting_input"] = NudgePass.AwaitingInput,
        ["publish_blocked"] = NudgePass.IssueListing,
        ["publish_failed"] = NudgePass.IssueListing,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    internal static IReadOnlyList<NudgePass> Passes { get; } = [.. ByState.Values.Distinct().Order()];
}
