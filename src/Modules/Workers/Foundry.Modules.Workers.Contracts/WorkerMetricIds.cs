using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>A run field a spend figure is grouped by.</summary>
public enum WorkerRunDimension
{
    Role,
    Demand,
    Model,
    Kind,

    /// <summary>The repository the run prepared; a dimension of cost only.</summary>
    Repository,
}

/// <summary>A token bucket the API bills separately.</summary>
public enum WorkerTokenKind
{
    /// <summary>Uncached input tokens.</summary>
    Input,
    CacheRead,
    CacheCreation,
    Output,
}

/// <summary>
/// The stable ids and one-line definitions of the run figures. An id never changes meaning once a role has cited it;
/// each definition starts with the number of the improvement metric group it belongs to. A run is in the window when it
/// completed or failed in it.
/// </summary>
public static class WorkerMetricIds
{
    private const string Key = MetricTemplate.KeyPlaceholder;

    /// <summary>The key a grouped figure uses for runs whose grouping field was not recorded.</summary>
    public const string UnknownKey = "unknown";

    /// <summary>The verdict state of a terminal run that recorded no verdict.</summary>
    public const string NoVerdictKey = "none";

    /// <summary>The demand key of a run whose role has no demand.</summary>
    public const string NoDemandKey = "none";

    /// <summary>The kind key of a run whose role claims no issue, so it has no dispatch context.</summary>
    public const string NoKindKey = "none";

    /// <summary>The principle key of a review finding that cites no principle id.</summary>
    public const string NoPrincipleKey = "none";

    /// <summary>The path key of a failed <c>StructuredOutput</c> call whose error text names no schema path.</summary>
    public const string UnparsedPathKey = "unparsed";

    /// <summary>The model key of a run whose managed settings named no model, so the account default applied.</summary>
    public const string DefaultModelKey = "default";

    /// <summary>The key of <see cref="RunsWithFailedCall"/> over every tool: a run counts once whichever tools failed.</summary>
    public const string AllToolsKey = "all";

    /// <summary>
    /// When runs began recording their container start and end (<c>started_at</c>, <c>exited_at</c>): a figure that
    /// needs either has no data over a window that ends at or before it.
    /// </summary>
    public static readonly DateTimeOffset ContainerTimesRecordedSince = new(2026, 12, 8, 7, 40, 0, TimeSpan.Zero);

    public static WorkerMetricDefinition FailureRate { get; } = new(
        "workers.failure_rate",
        "(25) Runs of every role that failed in the window; denominator: runs that completed or failed in the window.",
        MetricDirection.LowerIsBetter);

    /// <summary>The hours pauses of one reason held dispatch while Foundry was running.</summary>
    public static WorkerMetricDefinition DispatchPausedHours(string reason) => WorkerMetricDefinition.Keyed(
        "workers.dispatch_paused_hours.by_reason",
        reason,
        $"(25) Hours Dispatch Pause Intervals of reason {Key} held dispatch in the window while Foundry was running: the union of "
        + "that reason's intervals, an interval still open cut at the window's end, minus downtime. Only time after both "
        + "pause intervals and Host Sessions were recorded is measured; no data when none of the window is. No "
        + "denominator.",
        MetricDirection.LowerIsBetter);

    public static WorkerMetricDefinition Failures(string role, string category) => WorkerMetricDefinition.Keyed(
        $"workers.failures.{role}",
        category,
        $"(1) {role} runs that failed in the window with category {Key}; "
        + $"denominator: {role} runs that completed or failed in the window.",
        MetricDirection.LowerIsBetter);

    public static WorkerMetricDefinition Verdicts(string role, string status) => WorkerMetricDefinition.Keyed(
        $"workers.verdicts.{role}",
        status,
        $"(3) {role} runs that ended in the window with verdict state {Key} (none: no verdict recorded); "
        + $"denominator: {role} runs that completed or failed in the window.",
        status == NoVerdictKey ? MetricDirection.LowerIsBetter : MetricDirection.None);

    public static WorkerMetricDefinition Tokens(WorkerTokenKind kind, WorkerRunDimension dimension, string key) =>
        WorkerMetricDefinition.Keyed(
            $"workers.tokens.{ToToken(kind)}.by_{ToTokensAndTurnsToken(dimension)}",
            key,
            $"(6) {ToToken(kind)} tokens of the runs in the window whose {ToToken(dimension)} is {Key}; unknown: those "
            + "runs with no recorded count; denominator: those runs with a recorded count.",
            MetricDirection.LowerIsBetter);

    public static WorkerMetricDefinition Cost(WorkerRunDimension dimension, string key) => WorkerMetricDefinition.Keyed(
        $"workers.cost.by_{ToToken(dimension)}",
        key,
        $"(6) Cost in USD of the runs in the window whose {ToToken(dimension)} is {Key}; unknown: those runs with no "
        + "recorded cost; denominator: those runs with a recorded cost.",
        MetricDirection.LowerIsBetter);

    public static WorkerMetricDefinition Turns(WorkerRunDimension dimension, string key) => WorkerMetricDefinition.Keyed(
        $"workers.turns.by_{ToTokensAndTurnsToken(dimension)}",
        key,
        $"(6) Turns of the runs in the window whose {ToToken(dimension)} is {Key}; unknown: those runs with no result "
        + "summary; denominator: those runs with a result summary.",
        MetricDirection.LowerIsBetter);

    public static WorkerMetricDefinition CostUnavailable(string reason) => WorkerMetricDefinition.Keyed(
        "workers.cost.unavailable",
        reason,
        $"(6) Runs in the window with no recorded cost because {Key}; denominator: runs in the window.",
        MetricDirection.LowerIsBetter);

    /// <summary>Returned once per issue with runs in the window, carrying that issue's id.</summary>
    public static WorkerMetricDefinition SpendByIssue { get; } = new(
        "workers.spend.by_issue",
        "(6) Cost in USD of the issue's runs in the window; unknown: its runs with no recorded cost; "
        + "denominator: its runs with a recorded cost.");

    public static WorkerMetricDefinition MissingBinaries(string binary) => WorkerMetricDefinition.Keyed(
        "workers.tool_errors.missing_binary",
        binary,
        $"(7) Times a failed Bash call reported binary {Key} not found in runs in the window; unknown: runs with no "
        + "captured transcript; denominator: runs with a captured transcript.",
        MetricDirection.LowerIsBetter);

    public static WorkerMetricDefinition FailedToolCalls(string tool) => WorkerMetricDefinition.Keyed(
        "workers.tool_errors.failed_call",
        tool,
        $"(7) Failed {Key} tool calls in runs in the window; unknown: runs with no captured transcript; "
        + "denominator: runs with a captured transcript.",
        MetricDirection.LowerIsBetter);

    public static WorkerMetricDefinition RunsWithMissingBinary(string binary) => WorkerMetricDefinition.Keyed(
        "workers.tool_errors.runs_with_missing_binary",
        binary,
        $"(7) Runs in the window in which a failed Bash call reported binary {Key} not found; unknown: runs with no "
        + "captured transcript; denominator: runs with a captured transcript.",
        MetricDirection.LowerIsBetter);

    public static WorkerMetricDefinition RunsWithFailedCall(string tool) => WorkerMetricDefinition.Keyed(
        "workers.tool_errors.runs_with_failed_call",
        tool,
        $"(7) Runs in the window with at least one failed {Key} tool call (all: any tool, each run counted once); unknown: "
        + "runs with no captured transcript; "
        + "denominator: runs with a captured transcript.",
        MetricDirection.LowerIsBetter);

    public static WorkerMetricDefinition StructuredOutputViolations(string role, string path) => WorkerMetricDefinition.Keyed(
        $"workers.tool_errors.structured_output.{role}",
        path,
        $"(7) {role} runs in the window with at least one failed StructuredOutput call whose first violated schema path "
        + $"is {Key} (unparsed: no path in the error); unknown: {role} runs with no captured transcript; "
        + $"denominator: {role} runs with a captured transcript.",
        MetricDirection.LowerIsBetter);

    public static WorkerMetricDefinition Friction(string category) => WorkerMetricDefinition.Keyed(
        "workers.friction",
        category,
        $"(8) Friction items of category {Key} the verdicts of runs in the window reported; unknown: runs with no "
        + "recorded friction; denominator: runs with recorded friction.",
        MetricDirection.LowerIsBetter);

    public static WorkerMetricDefinition ReviewFindingsByCategory(string category) => WorkerMetricDefinition.Keyed(
        "workers.review.findings.by_category",
        category,
        $"(9) Findings of category {Key} in the review verdicts recorded by review runs in the window; "
        + "denominator: review runs in the window that recorded a verdict of their own.",
        MetricDirection.LowerIsBetter);

    public static WorkerMetricDefinition ReviewFindingsByPrinciple(string principle) => WorkerMetricDefinition.Keyed(
        "workers.review.findings.by_principle",
        principle,
        $"(9) Findings citing principle {Key} (none: no principle id) in the review verdicts recorded by review "
        + "runs in the window; denominator: review runs in the window that recorded a verdict of their own.",
        MetricDirection.LowerIsBetter);

    public static WorkerMetricDefinition ReviewFindingsBySeverity(string severity) => WorkerMetricDefinition.Keyed(
        "workers.review.findings.by_severity",
        severity,
        $"(9) {Key} findings in the review verdicts recorded by review runs in the window; "
        + "denominator: review runs in the window that recorded a verdict of their own.",
        MetricDirection.LowerIsBetter);

    public static WorkerMetricDefinition ReviewOutcomes(string outcome) => WorkerMetricDefinition.Keyed(
        "workers.review.outcomes",
        outcome,
        $"(9) Review runs in the window whose recorded verdict's outcome is {Key}; "
        + "denominator: review runs in the window that recorded a verdict of their own.");

    public static WorkerMetricDefinition LanguageRuleLoaded(string rule) => WorkerMetricDefinition.Keyed(
        "workers.language_rules.loaded",
        rule,
        $"(15) Runs in the window of roles that carry Language Rules whose recorded loads include rule {Key}; unknown: "
        + "those runs with no recorded loads; denominator: those runs with recorded loads.");

    public static WorkerMetricDefinition LanguageSkillLoaded(string skill) => WorkerMetricDefinition.Keyed(
        "workers.language_skills.loaded",
        skill,
        $"(15) Runs in the window of roles that carry Language Rules whose recorded loads include skill {Key}; unknown: "
        + "those runs with no recorded loads; denominator: those runs with recorded loads.");

    public static WorkerMetricDefinition NeverUsedFailureCategoriesWindowBeyondEver { get; } = new(
        "workers.never_used.failure_categories.window_beyond_ever",
        "(14) Declared failure categories a run that failed before the window began raised and no run that failed in "
        + "the window raised; denominator: declared categories.");

    public static WorkerMetricDefinition NeverUsedFailureCategoriesEver { get; } = new(
        "workers.never_used.failure_categories.ever",
        "(14) Declared failure categories no failed run ever raised; denominator: declared categories.");

    public static WorkerMetricDefinition ClaimPhaseP50 { get; } = Phase(
        "claim", 50, "from its claim (created_at) to its start attempt (start_attempted_at)");

    public static WorkerMetricDefinition ClaimPhaseP90 { get; } = Phase(
        "claim", 90, "from its claim (created_at) to its start attempt (start_attempted_at)");

    public static WorkerMetricDefinition StartPhaseP50 { get; } = Phase(
        "start", 50, "from its start attempt (start_attempted_at) to its container start (started_at)");

    public static WorkerMetricDefinition StartPhaseP90 { get; } = Phase(
        "start", 90, "from its start attempt (start_attempted_at) to its container start (started_at)");

    public static WorkerMetricDefinition PublishPhaseP50 { get; } = Phase(
        "publish", 50, "from its container end (exited_at) to its publish (published_at)");

    public static WorkerMetricDefinition PublishPhaseP90 { get; } = Phase(
        "publish", 90, "from its container end (exited_at) to its publish (published_at)");

    public static WorkerMetricDefinition SettlePhaseP50 { get; } = Phase(
        "settle", 50, "from its publish (published_at) to its completion or failure");

    public static WorkerMetricDefinition SettlePhaseP90 { get; } = Phase(
        "settle", 90, "from its publish (published_at) to its completion or failure");

    public static WorkerMetricDefinition AgentPhaseP50(string role) => AgentPhase(50, role);

    public static WorkerMetricDefinition AgentPhaseP90(string role) => AgentPhase(90, role);

    public static WorkerMetricDefinition DependencyScanP50 { get; } = new(
        "workers.phases.dependency_scan.p50",
        DependencyScanDefinition(50),
        MetricDirection.LowerIsBetter);

    public static WorkerMetricDefinition DependencyScanP90 { get; } = new(
        "workers.phases.dependency_scan.p90",
        DependencyScanDefinition(90),
        MetricDirection.LowerIsBetter);

    /// <summary>Returned once over all runs and once per repository the runs prepared, carrying that repository's id.</summary>
    public static WorkerMetricDefinition PrepareP90 { get; } = new(
        "workers.phases.prepare.p90",
        "(16) 90th percentile seconds the Publisher's Prepare took, nearest rank over runs that completed or failed in "
        + "the window and recorded it, a failed Prepare included; with a repository id, only that repository's runs; "
        + "denominator: those runs. Unknown is always 0: a run with no Prepare time ran none or ended before it was kept.",
        MetricDirection.LowerIsBetter);

    private static WorkerMetricDefinition Phase(string phase, int percentile, string span) => new(
        $"workers.phases.{phase}.p{percentile}",
        $"(16) {PercentileName(percentile)} seconds a run took {span}, nearest rank over runs that completed or failed in "
        + "the window and reached both times; unknown: those runs missing either time; denominator: those that reached "
        + "both. A carried review approval is left out.",
        MetricDirection.LowerIsBetter);

    private static WorkerMetricDefinition AgentPhase(int percentile, string role) => WorkerMetricDefinition.Keyed(
        $"workers.phases.agent.p{percentile}",
        role,
        $"(16) {PercentileName(percentile)} seconds a {Key} run's container ran, from its start (started_at) to its end "
        + $"(exited_at), nearest rank over {Key} runs that completed or failed in the window and reached both times; "
        + "unknown: those runs missing either time; denominator: those that reached both. A carried review approval is "
        + "left out.",
        MetricDirection.LowerIsBetter);

    private static string DependencyScanDefinition(int percentile) =>
        $"(16) {PercentileName(percentile)} seconds a review run's dependency scan took, nearest rank over runs that "
        + "completed or failed in the window and scanned because a Dependency Manifest changed, a failed scan included; "
        + "denominator: those runs. Unknown is always 0: a run with no scan time did not scan or ended before it was kept.";

    private static string PercentileName(int percentile) => percentile == 50 ? "Median" : $"{percentile}th percentile";

    private static string ToToken(WorkerRunDimension dimension) => dimension switch
    {
        WorkerRunDimension.Role => "role",
        WorkerRunDimension.Demand => "demand",
        WorkerRunDimension.Model => "model",
        WorkerRunDimension.Kind => "kind",
        WorkerRunDimension.Repository => "repository",
        _ => throw new ArgumentOutOfRangeException(nameof(dimension), dimension, "Unknown run dimension."),
    };

    /// <remarks>No chart reads tokens or turns per repository, so those figures have no repository split.</remarks>
    private static string ToTokensAndTurnsToken(WorkerRunDimension dimension) => dimension == WorkerRunDimension.Repository
        ? throw new ArgumentOutOfRangeException(nameof(dimension), dimension, "Repository is a dimension of cost only.")
        : ToToken(dimension);

    private static string ToToken(WorkerTokenKind kind) => kind switch
    {
        WorkerTokenKind.Input => "input",
        WorkerTokenKind.CacheRead => "cache_read",
        WorkerTokenKind.CacheCreation => "cache_creation",
        WorkerTokenKind.Output => "output",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown token kind."),
    };
}
