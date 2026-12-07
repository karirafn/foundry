using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Issues.Domain.ValueObjects;

/// <summary>What an issue state does when its pull request closes without merging.</summary>
internal abstract record PullRequestClosedReaction
{
    private PullRequestClosedReaction()
    {
    }

    /// <summary>The state transitions to <see cref="ContinuableFailedIssue"/>.</summary>
    public sealed record Fail(Func<string, FailureCategory, DateTimeOffset, ContinuableFailedIssue> ToFailed)
        : PullRequestClosedReaction;

    /// <summary>Nothing happens.</summary>
    public sealed record Ignore : PullRequestClosedReaction
    {
        private Ignore()
        {
        }

        public static Ignore Instance { get; } = new();
    }
}
