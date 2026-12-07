using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.ContainerSpec;

/// <summary>What a review run's prompt shows beyond the issue: the facts code computed, and the pull request's description.</summary>
internal sealed record ReviewPromptInput(SuppliedReviewFacts Facts, LivePullRequestBody Description)
{
    /// <summary>
    /// The issue's latest attached screenshot set, listed only when the run mounts the issue's screenshot volume. Not part
    /// of <see cref="Facts"/>, so the stored facts and the checks that compare them are unchanged.
    /// </summary>
    public IReadOnlyList<ListedScreenshot> Screenshots { get; init; } = [];
}
