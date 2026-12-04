using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.ValueObjects;

namespace Foundry.Modules.Improvement.Domain.Postmortems;

/// <summary>
/// Where a finished issue's postmortem stands. The values are in lifecycle order: a record only moves to a later one, and
/// <see cref="Skipped"/>, <see cref="Completed"/> and <see cref="Failed"/> end it.
/// </summary>
internal enum PostmortemStatus
{
    Requested,
    Claimed,
    Running,
    Skipped,
    Completed,
    Failed,
}

internal static class PostmortemStatusTokenTable
{
    public static TokenTable<PostmortemStatus> Table { get; } = new(
        (PostmortemStatusTokens.Skipped, PostmortemStatus.Skipped),
        (PostmortemStatusTokens.Requested, PostmortemStatus.Requested),
        (PostmortemStatusTokens.Claimed, PostmortemStatus.Claimed),
        (PostmortemStatusTokens.Running, PostmortemStatus.Running),
        (PostmortemStatusTokens.Completed, PostmortemStatus.Completed),
        (PostmortemStatusTokens.Failed, PostmortemStatus.Failed));
}

/// <summary>Why a finished issue got no postmortem.</summary>
internal enum PostmortemSkippedReason
{
    NoFriction,
    SwitchedOff,
    IssueRemoved,
    Untracked,
}

internal static class PostmortemSkippedReasonTokenTable
{
    public static TokenTable<PostmortemSkippedReason> Table { get; } = new(
        (PostmortemSkippedReasonTokens.NoFriction, PostmortemSkippedReason.NoFriction),
        (PostmortemSkippedReasonTokens.SwitchedOff, PostmortemSkippedReason.SwitchedOff),
        (PostmortemSkippedReasonTokens.IssueRemoved, PostmortemSkippedReason.IssueRemoved),
        (PostmortemSkippedReasonTokens.Untracked, PostmortemSkippedReason.Untracked));
}
