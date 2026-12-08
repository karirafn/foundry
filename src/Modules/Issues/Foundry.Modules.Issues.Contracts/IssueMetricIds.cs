using Foundry.Shared;

namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// The stable ids and one-line definitions of the lifecycle figures. An id never changes meaning once a role has cited
/// it; each definition starts with the number of the improvement metric group it belongs to.
/// </summary>
public static class IssueMetricIds
{
    private const string Key = MetricTemplate.KeyPlaceholder;

    public static IssueMetricDefinition RevisionsByTrigger(string trigger) => IssueMetricDefinition.Keyed(
        "issues.revisions.by_trigger",
        trigger,
        $"(2) Revisions a {Key} trigger started in the window: an issue's first transition row of a round above 1; "
        + "denominator: all revisions started in the window.");

    public static IssueMetricDefinition RoundsMax { get; } = new(
        "issues.rounds.max",
        "(2) The highest round any issue reached on its transition rows in the window; "
        + "denominator: issues with a transition row in the window.");

    public static IssueMetricDefinition RoundsDistribution(int round) => IssueMetricDefinition.Keyed(
        "issues.rounds.distribution",
        round.ToString(System.Globalization.CultureInfo.InvariantCulture),
        $"(2) Issues whose highest round on their transition rows in the window is {Key}; "
        + "denominator: issues with a transition row in the window.");

    public static IssueMetricDefinition QuestionRounds { get; } = new(
        "issues.questions.rounds",
        "(4) Question rounds (asked clarification rounds) asked in the window; "
        + "denominator: issues with a transition row in the window.",
        MetricDirection.LowerIsBetter);

    public static IssueMetricDefinition BareReplies { get; } = new(
        "issues.questions.bare_replies",
        "(4) Question rounds answered in the window by a single comment of 10 characters or fewer; "
        + "denominator: question rounds answered in the window.",
        MetricDirection.LowerIsBetter);

    public static IssueMetricDefinition DemandEscalations { get; } = new(
        "issues.demand.escalations",
        "(5) Issues whose implement demand escalated to demanding in the window; unknown: escalated issues with no "
        + "recorded escalation time or cause; denominator: issues with a transition row in the window.",
        MetricDirection.LowerIsBetter);

    public static IssueMetricDefinition DemandEscalationsByCause(string cause) => IssueMetricDefinition.Keyed(
        "issues.demand.escalations",
        cause,
        $"(5) Issues whose implement demand a {Key} revision escalated to demanding in the window; "
        + "denominator: issues whose demand escalated in the window.");

    public static IssueMetricDefinition DemandingWithoutRevision { get; } = new(
        "issues.demand.demanding_without_revision",
        "(5) Demanding issues that entered completed in the window still in round 1, so they needed no revision; "
        + "denominator: demanding issues that entered completed in the window.",
        MetricDirection.HigherIsBetter);

    public static IssueMetricDefinition TimeInStepP50(string step) => IssueMetricDefinition.Keyed(
        "issues.time_in_step.p50",
        step,
        $"(11) Median seconds an issue stayed on the {Key} step, nearest rank over stays that started and ended in the "
        + "window; denominator: those finished stays.");

    public static IssueMetricDefinition TimeInStepP90(string step) => IssueMetricDefinition.Keyed(
        "issues.time_in_step.p90",
        step,
        $"(11) 90th percentile seconds an issue stayed on the {Key} step, nearest rank over stays that started and "
        + "ended in the window; denominator: those finished stays.");

    public static IssueMetricDefinition OperatorInterventions { get; } = new(
        "issues.interventions.operator",
        "(12) Transition rows in the window an operator caused in the dashboard; unknown: rows with no recorded actor; "
        + "denominator: rows in the window with a recorded actor.",
        MetricDirection.LowerIsBetter);

    public static IssueMetricDefinition OperatorInterventionsByState(string state) => IssueMetricDefinition.Keyed(
        "issues.interventions.operator",
        state,
        $"(12) Transition rows in the window by which an operator put an issue in {Key}; unknown: rows with no "
        + "recorded actor; denominator: rows in the window with a recorded actor.",
        MetricDirection.LowerIsBetter);

    public static IssueMetricDefinition FlakyChecks { get; } = new(
        "issues.flaky_checks",
        "(13) Issues whose checks read passed after a checks_rerun with no revision between them in the window; "
        + "denominator: issues with a checks_rerun row in the window.",
        MetricDirection.LowerIsBetter);

    public static IssueMetricDefinition DetectionToClaimP50 { get; } = new(
        "issues.detection_to_claim.p50",
        "(18) Median seconds from an issue's detection to its first triage claim (first triage_in_progress row), nearest "
        + "rank over issues first claimed in the window; unknown: issues detected before the transition log began; "
        + "denominator: the issues counted.",
        MetricDirection.LowerIsBetter);

    public static IssueMetricDefinition DetectionToClaimP90 { get; } = new(
        "issues.detection_to_claim.p90",
        "(18) 90th percentile seconds from an issue's detection to its first triage claim (first triage_in_progress row), "
        + "nearest rank over issues first claimed in the window; unknown: issues detected before the transition log "
        + "began; denominator: the issues counted.",
        MetricDirection.LowerIsBetter);

    public static IssueMetricDefinition ChecksPassFirstPush { get; } = new(
        "issues.checks_pass.first_push",
        "(19) First pushes (after_run row at round 1 behind a fresh run) in the window whose checks passed, including "
        + "checks that read red and passed on rerun with no revision between; pushes with no checks detected are left "
        + "out; unknown: pushes with an unlinkable run or an unclassifiable next row; denominator: first pushes that "
        + "passed or failed.",
        MetricDirection.HigherIsBetter);

    public static IssueMetricDefinition ChecksPassByRunKind(string kind) => IssueMetricDefinition.Keyed(
        "issues.checks_pass.by_run_kind",
        kind,
        $"(19) Pushes of a {Key} run in the window (fresh, or the revision trigger) whose checks passed, across "
        + "repositories; pushes with no checks detected are left out; unknown: pushes with an unlinkable run or an "
        + "unclassifiable next row; denominator: pushes of that kind that passed or failed.",
        MetricDirection.HigherIsBetter);

    public static IssueMetricDefinition OutsideCommits { get; } = new(
        "issues.outside_commits",
        "(20) Issues with a push in the window that had outside commits seen: new commits reached the pull request "
        + "after its checks verdict (head_moved) or the branch diverged, excluding force-push-protected; outside commits "
        + "include bots and formatters, not only people, and a commit merged cleanly during a run is not seen; unknown: "
        + "issues with a branch_diverged row recording no reason; denominator: issues with a push in the window.",
        MetricDirection.LowerIsBetter);

    public static IssueMetricDefinition NeverUsedStatesWindowBeyondEver { get; } = new(
        "issues.never_used.states.window_beyond_ever",
        "(14) Declared lifecycle states an issue entered before the window began and no issue entered in the window; "
        + "denominator: declared states.");

    public static IssueMetricDefinition NeverUsedStatesEver { get; } = new(
        "issues.never_used.states.ever",
        "(14) Declared lifecycle states no issue ever entered; denominator: declared states.");

    public static IssueMetricDefinition NeverUsedCausesWindowBeyondEver { get; } = new(
        "issues.never_used.causes.window_beyond_ever",
        "(14) Declared state:cause transition pairs a row recorded before the window began and no row recorded in the "
        + "window; denominator: declared pairs.");

    public static IssueMetricDefinition NeverUsedCausesEver { get; } = new(
        "issues.never_used.causes.ever",
        "(14) Declared state:cause transition pairs no row ever recorded; denominator: declared pairs.");

    /// <summary>
    /// The set <see cref="IIssueMetricsQueries.GetCompletedIssueIdsAsync"/> returns. Completed also covers an issue the
    /// provider closed without a merge, so the set is issues that reached completed, not merged pull requests.
    /// </summary>
    public static IssueMetricDefinition CompletedIssues { get; } = new(
        "issues.completed",
        "(6) Issues that entered completed in the window; completed also covers issues closed without a merged pull "
        + "request.");
}
