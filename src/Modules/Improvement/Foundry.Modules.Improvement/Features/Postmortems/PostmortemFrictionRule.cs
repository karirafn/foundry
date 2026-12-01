using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

namespace Foundry.Modules.Improvement.Features.Postmortems;

/// <summary>
/// Decides whether a finished issue had friction that code cannot explain, so a postmortem should judge it. Every other
/// failure is already named by its category and is only counted in the metrics.
/// </summary>
internal static class PostmortemFrictionRule
{
    /// <summary>The failure categories whose cause code cannot name.</summary>
    public static readonly IReadOnlySet<string> JudgmentFailureCategories = new HashSet<string>(StringComparer.Ordinal)
    {
        "non_zero_exit",
        "timed_out",
        "turn_limit",
        "container_error",
        "verdict_invalid",
    };

    private const string RevisionStatePrefix = "revision_";

    public static bool NeedsJudgment(FinishedIssueDispatch issue, IReadOnlyList<IssueRunFact> runs)
    {
        ArgumentNullException.ThrowIfNull(issue);
        ArgumentNullException.ThrowIfNull(runs);

        bool revisionRound = issue.Transitions.Any(t => t.State.StartsWith(RevisionStatePrefix, StringComparison.Ordinal));
        bool questionRound = issue.Clarifications.Any(round => round is Clarification.Asked);
        bool brokenVerdict = runs.Any(run => run.VerdictStatus is "missing" or "invalid");
        bool judgmentFailure = runs.Any(run => run.FailureCategory is { } category && JudgmentFailureCategories.Contains(category));

        return revisionRound || questionRound || issue.DemandEscalated || brokenVerdict || judgmentFailure;
    }
}
