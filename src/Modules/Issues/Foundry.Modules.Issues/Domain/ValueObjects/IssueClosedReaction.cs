using Foundry.Modules.Issues.Domain.Entities.States;

namespace Foundry.Modules.Issues.Domain.ValueObjects;

/// <summary>What an issue state does when its provider issue closes.</summary>
internal abstract record IssueClosedReaction
{
    private IssueClosedReaction()
    {
    }

    /// <summary>The state transitions to <see cref="CompletedIssue"/>.</summary>
    public sealed record Complete(Func<DateTimeOffset, CompletedIssue> ToCompleted) : IssueClosedReaction;

    /// <summary>A resting state: hard-deleted when the issue is untracked.</summary>
    public sealed record Rest : IssueClosedReaction
    {
        private Rest()
        {
        }

        public static Rest Instance { get; } = new();
    }

    /// <summary>The state is kept; nothing happens.</summary>
    public sealed record Preserve : IssueClosedReaction
    {
        private Preserve()
        {
        }

        public static Preserve Instance { get; } = new();
    }
}
