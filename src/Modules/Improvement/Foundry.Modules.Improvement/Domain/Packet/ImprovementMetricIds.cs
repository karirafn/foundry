using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Packet;

/// <summary>
/// The ids and one-line definitions of the packet entries the Improvement module computes itself. Figures a source
/// module computes keep the id and definition that module gives them (<c>workers.*</c>, <c>issues.*</c>); a figure
/// composed here that describes one module's subject keeps that module's prefix, so a moved figure keeps its id. An id
/// never changes meaning once a role has cited it; each definition starts with the number of its improvement metric group.
/// </summary>
internal static class ImprovementMetricIds
{
    private const string Key = MetricTemplate.KeyPlaceholder;

    /// <summary>The packet's window: the 30 days before the audit.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(30);

    /// <summary>
    /// How long after a merge a bug fix on the same production paths counts as its follow-up; a merge counts only once
    /// this period has ended.
    /// </summary>
    public static readonly TimeSpan FollowUpPeriod = TimeSpan.FromDays(14);

    private const string ReadyWaitPrefix = "improvement.ready_wait";

    public static PacketEntryDefinition CostPerCompletedIssue { get; } = new(
        "improvement.cost_per_completed_issue",
        "(6) Summed cost in USD of the window's runs of the issues that entered completed in the window, over those "
        + "issues whose runs in the window all recorded a cost; value divided by denominator is the cost per completed "
        + "issue. Completed also covers issues closed without a merged pull request. Unknown: completed issues with no run "
        + "in the window or a run with no recorded cost.",
        MetricDirection.LowerIsBetter);

    public static PacketEntryDefinition MissedWebhookChanges(MissedChangeCategory category) => new(
        $"monitoring.missed_webhook_changes.{ToToken(category)}",
        $"(10) Missed Changes of category {ToToken(category)} over all repositories in the window: provider changes a "
        + "scheduled poll found that no webhook delivery announced; no denominator.",
        MetricDirection.LowerIsBetter);

    /// <summary>One repository's share of <see cref="MissedWebhookChanges"/>; its id ends in the repository id.</summary>
    public static PacketEntryDefinition MissedWebhookChanges(MissedChangeCategory category, MonitoredRepositoryId repositoryId) =>
        PacketEntryDefinition.Keyed(
            $"monitoring.missed_webhook_changes.{ToToken(category)}",
            repositoryId.Value.ToString(),
            $"(10) Missed Changes of category {ToToken(category)} of repository {Key} in the window: provider "
            + "changes a scheduled poll found that no webhook delivery announced; no denominator.",
            MetricDirection.LowerIsBetter);

    /// <summary>
    /// The <paramref name="percentile"/> (50 or 90) of the seconds an issue of <paramref name="queue"/> stayed ready for
    /// dispatch while an applicable pause held it, or, when <paramref name="paused"/> is false, while none did.
    /// </summary>
    public static PacketEntryDefinition ReadyWait(bool paused, int percentile, ReadyQueue queue)
    {
        string rank = percentile switch
        {
            50 => "Median",
            90 => "90th percentile",
            _ => throw new ArgumentOutOfRangeException(nameof(percentile), percentile, "Ready wait reports p50 and p90 only."),
        };
        string held = paused
            ? "while Foundry was running and an operator, usage-limit, own-host or (for repositories declaring Package "
                + "Sources) package-proxy pause held dispatch"
            : "while Foundry was running with no applicable pause holding it";
        string contains = paused
            ? ""
            : " Includes waits for a free Worker Slot, dispatcher tick latency and every other wait besides an "
                + "applicable pause.";

        return PacketEntryDefinition.Keyed(
            $"{ReadyWaitPrefix}.{(paused ? "paused" : "unpaused")}.p{percentile}",
            ReadyQueueToken(queue),
            $"(17) {rank} seconds a {Key} issue stayed ready for dispatch {held}, nearest rank over stays that started "
            + $"and were claimed in the window; downtime between Host Sessions is in neither part; denominator: those "
            + $"stays.{contains} Unknown: stays that started before pause intervals or Host Sessions were recorded or "
            + "whose repository is not known.",
            MetricDirection.LowerIsBetter);
    }

    private const string WhileRunning =
        "while Foundry was running: downtime between Host Sessions is left out";

    /// <summary>The <paramref name="percentile"/> (50 or 90) of the running seconds from an issue's detection to its start.</summary>
    public static PacketEntryDefinition DetectionToClaim(int percentile) => new(
        $"issues.detection_to_claim.p{percentile}",
        $"(18) {Rank(percentile)} seconds from an issue's detection to its start (its first worker run claim of any "
        + $"kind) {WhileRunning}, nearest rank over issues started in the window; unknown: issues detected before the "
        + "transition log began or before the first recorded Host Session; denominator: the issues counted.",
        MetricDirection.LowerIsBetter);

    /// <summary>The <paramref name="percentile"/> (50 or 90) of the running seconds from an issue's start to its completion.</summary>
    public static PacketEntryDefinition StartToFinish(int percentile) => new(
        $"issues.start_to_finish.p{percentile}",
        $"(25) {Rank(percentile)} seconds from an issue's start (its first worker run claim of any kind) to its "
        + $"completion {WhileRunning}, nearest rank over issues completed in the window, merged or closed; unknown: "
        + "issues with no recorded start or started before the first recorded Host Session; denominator: the issues "
        + "counted.",
        MetricDirection.LowerIsBetter);

    /// <summary>The issues completed in the window whose pull request merged, or that were closed without a merge.</summary>
    public static PacketEntryDefinition CompletedByOutcome(bool merged) => PacketEntryDefinition.Keyed(
        CompletedByOutcomePrefix,
        merged ? "merged" : "closed",
        $"(25) Issues completed in the window with outcome {Key} (merged: their pull request merged; closed: closed "
        + "without a merge); the two keys sum to the issues completed in the window. No denominator.",
        MetricDirection.HigherIsBetter);

    public static PacketEntryDefinition SlotUse { get; } = new(
        "workers.slot_use",
        "(25) Worker Slot hours held in the window while Foundry was running: for each run whose container stopped, the "
        + "overlap of its claim (created_at) to its container stop (exited_at) with the window, downtime left out. "
        + "Denominator: the Max concurrent setting's value when computed times the hours Foundry was running in the "
        + "window; value divided by denominator is the share of slots in use. Only time after both container stops and "
        + "Host Sessions were recorded is measured; no data when none of it was running time. Unknown: runs that "
        + "completed or failed in the window with no recorded container stop.",
        MetricDirection.HigherIsBetter);

    private const string CompletedByOutcomePrefix = "issues.completed.by_outcome";

    private static string Rank(int percentile) => percentile switch
    {
        50 => "Median",
        90 => "90th percentile",
        _ => throw new ArgumentOutOfRangeException(nameof(percentile), percentile, "Flow figures report p50 and p90 only."),
    };

    private const string OutboxDeadLettersPrefix = "improvement.outbox_dead_letters";

    private const string OutboxDeadLettersDefinition =
        "Outbox messages whose delivery failed the relay's maximum attempts and stays unprocessed";

    private const string OutboxDeadLettersScope =
        "Counts every such message ever recorded, regardless of the window. No denominator.";

    public static PacketEntryDefinition OutboxDeadLetters { get; } = new(
        OutboxDeadLettersPrefix,
        $"(21) {OutboxDeadLettersDefinition}. {OutboxDeadLettersScope}",
        MetricDirection.LowerIsBetter);

    /// <summary>
    /// The <see cref="OutboxDeadLetters"/> of one event type, keyed by its short type name, or by its namespace-qualified
    /// name when another dead-lettered type shares that short name.
    /// </summary>
    public static PacketEntryDefinition OutboxDeadLettersByType(string eventType) => PacketEntryDefinition.Keyed(
        $"{OutboxDeadLettersPrefix}.by_type",
        eventType,
        $"(21) {OutboxDeadLettersDefinition}, of event type {Key}. {OutboxDeadLettersScope}",
        MetricDirection.LowerIsBetter);

    private const string FeedbackAfterApprovalPrefix = "improvement.feedback_after_approval";

    /// <summary>
    /// The share of review approvals of <paramref name="outcome"/> (<c>approved</c>, <c>approved_for_person</c> or
    /// <c>all</c>, both together) whose person review ended in a person's review feedback.
    /// </summary>
    public static PacketEntryDefinition FeedbackAfterApproval(string outcome) => PacketEntryDefinition.Keyed(
        FeedbackAfterApprovalPrefix,
        outcome,
        $"(22) Review approvals with outcome {Key} (all: approved and approved_for_person together) completed in the "
        + "window that a person's review feedback followed: the issue's next revision_queued row with cause "
        + "review_feedback came before the issue's next review run completed and before the window's end. Denominator: "
        + "approvals that reached person review, whose issue entered review after the approval and before the next review "
        + "run, and left it before the window's end; an approval that auto-merged never reached person review. Counts "
        + "only feedback a person gave, so it is not the reviewer's miss rate: a zero can mean the reviewer was right, "
        + "the person merged without comment, or the feedback went elsewhere. Unknown: approvals whose person review was "
        + "still open at the window's end.",
        MetricDirection.LowerIsBetter);

    private const string NoTestLinesPrefix = "improvement.no_test_lines";

    private const string PullRequestSizePrefix = "improvement.pull_request_size";

    private const string AsOfLastReview =
        "Each pull request is read as of its last review: the issue's latest completed review run with review facts, a "
        + "carried approval included; commits pushed after that review are not included, and deleted lines are never "
        + "counted.";

    private const string MergedUnknown = "Unknown: merged issues with no completed review run that has review facts.";

    /// <summary>
    /// The share of one repository's merged pull requests that add production lines and no test line.
    /// </summary>
    public static PacketEntryDefinition NoTestLines(MonitoredRepositoryId repositoryId) => PacketEntryDefinition.Keyed(
        NoTestLinesPrefix,
        repositoryId.Value.ToString(),
        $"(23) Merged pull requests of repository {Key} whose issue completed in the window that add at least one "
        + "production line and no test line. Denominator: those merged pull requests that add at least one production "
        + $"line; a documentation-only or test-only pull request is left out. {AsOfLastReview} No added test line is a "
        + "warning sign, not proof: some changes need no new test. "
        + MergedUnknown,
        MetricDirection.LowerIsBetter);

    /// <summary>
    /// The <paramref name="percentile"/> (50 or 90) of the production and test lines a merged pull request adds,
    /// across repositories.
    /// </summary>
    public static PacketEntryDefinition PullRequestSize(int percentile) => PacketEntryDefinition.Keyed(
        PullRequestSizePrefix,
        PullRequestSizeKey(percentile),
        $"(23) The {Key} (p50: median, p90: 90th percentile), across repositories, of the {PullRequestSizeBody}",
        MetricDirection.LowerIsBetter);

    /// <summary>The 90th percentile of <see cref="PullRequestSize"/> over one repository's merged pull requests.</summary>
    public static PacketEntryDefinition PullRequestSizeP90(MonitoredRepositoryId repositoryId) => PacketEntryDefinition.Keyed(
        $"{PullRequestSizePrefix}.p90",
        repositoryId.Value.ToString(),
        $"(23) The 90th percentile, in repository {Key}, of the {PullRequestSizeBody}",
        MetricDirection.LowerIsBetter);

    private const string PullRequestSizeBody =
        "added lines of a merged pull request whose issue completed in the window: lines of production and test paths, "
        + "class other (documentation and images) excluded, nearest rank. Denominator: the merged pull requests counted, "
        + "those adding no such line included. "
        + AsOfLastReview
        + " "
        + MergedUnknown;

    private static string PullRequestSizeKey(int percentile) => percentile switch
    {
        50 => "p50",
        90 => "p90",
        _ => throw new ArgumentOutOfRangeException(nameof(percentile), percentile, "Pull request size reports p50 and p90 only."),
    };

    private const string BugFixFollowUpPrefix = "improvement.bug_fix_follow_up";

    /// <summary>The key of <see cref="BugFixFollowUp"/> over every repository.</summary>
    private const string BugFixFollowUpTotalKey = "all";

    /// <summary>
    /// The share of matured merges that a bug fix touching the same production paths followed, in one repository, or
    /// in every repository under <see cref="BugFixFollowUpTotalKey"/>.
    /// </summary>
    public static PacketEntryDefinition BugFixFollowUp(MonitoredRepositoryId? repositoryId) => PacketEntryDefinition.Keyed(
        BugFixFollowUpPrefix,
        repositoryId?.Value.ToString() ?? BugFixFollowUpTotalKey,
        $"(24) Merged pull requests of repository {Key} (all: every repository) followed by a bug fix touching recent "
        + "work: another merged issue of kind bug in the same repository, completed after the merge and at most "
        + $"{FollowUpPeriod.Days} days after it, that changed at least one production path the merge changed. Counts only "
        + $"merges whose {FollowUpPeriod.Days}-day period ended in the window; merges younger than {FollowUpPeriod.Days} "
        + "days at the window's end are left out. Denominator: those matured merges. This counts a bug fix touching "
        + "recent work, not a regression: overlap is not cause, and paths such as migration snapshots or lockfiles can "
        + "overlap by chance. Only issues Foundry implemented are read, so fixes made outside Foundry are not seen. Each "
        + "pull request's paths are read as of its last review: the issue's latest completed review run with review "
        + "facts; commits pushed after that review are not included. Unknown: matured merges with no completed review run "
        + "that has review facts, or that no fix shares a production path with while a candidate fix has no such run.",
        MetricDirection.LowerIsBetter);

    public static PacketEntryDefinition SettingsAtDefault { get; } = new(
        "settings.never_used.at_default",
        "(14) Operator settings whose current value equals their default, named in items; this reflects current values "
        + "only, so a setting changed and then set back counts as at default; no denominator.");

    /// <summary>
    /// Stands in for a family of grouped source figures when the source returned none of them, so an empty window is
    /// told apart from a metric that does not exist.
    /// </summary>
    public static PacketEntryDefinition EmptyFamily(SourceFamily family) => new(
        family.Prefix,
        $"({family.Group}) No {family.Prefix}.* figure: the source had no rows to group in the window.");

    /// <summary>
    /// The families of grouped source figures: one entry per role, category, key or step. A family whose total figure
    /// the source always returns needs no stand-in when it is empty.
    /// </summary>
    public static IReadOnlyList<SourceFamily> GroupedFamilies { get; } =
    [
        new("workers.failures", 1, HasTotal: false),
        new("workers.verdicts", 3, HasTotal: false),
        new("workers.tokens", 6, HasTotal: false),
        new("workers.cost", 6, HasTotal: false),
        new("workers.turns", 6, HasTotal: false),
        new("workers.tool_errors", 7, HasTotal: false),
        new("workers.friction", 8, HasTotal: false),
        new("workers.review", 9, HasTotal: false),
        new("workers.language_rules", 15, HasTotal: false),
        new("workers.language_skills", 15, HasTotal: false),
        new("workers.phases", 16, HasTotal: true),
        new("issues.revisions.by_trigger", 2, HasTotal: false),
        new("issues.rounds.distribution", 2, HasTotal: false),
        new("issues.time_in_step", 11, HasTotal: false),
        new("issues.demand.escalations", 5, HasTotal: true),
        new("issues.interventions.operator", 12, HasTotal: true),
        new(ReadyWaitPrefix, 17, HasTotal: true),
        new("issues.detection_to_claim", 18, HasTotal: true),
        new("issues.start_to_finish", 25, HasTotal: true),
        new(CompletedByOutcomePrefix, 25, HasTotal: true),
        new("workers.dispatch_paused_hours.by_reason", 25, HasTotal: true),
        new("issues.checks_pass", 19, HasTotal: true),
        new("issues.outside_commits", 20, HasTotal: true),
        new(FeedbackAfterApprovalPrefix, 22, HasTotal: true),
        new(NoTestLinesPrefix, 23, HasTotal: false),
        new(PullRequestSizePrefix, 23, HasTotal: true),
        new(BugFixFollowUpPrefix, 24, HasTotal: true),
    ];

    /// <summary>
    /// Whether the size cap may drop the entry: a row of a grouped family or one repository's share of a figure.
    /// Totals, the never-used lists and the module's own figures are never dropped.
    /// </summary>
    public static bool IsDroppable(MetricEntry entry) =>
        entry.RepositoryId is not null
        || GroupedFamilies.Any(f => entry.Id.Value.StartsWith(f.Prefix + ".", StringComparison.Ordinal));

    /// <summary>The list an entry belongs to for the size cap: its id up to the last dot.</summary>
    public static string ListPrefix(MetricEntryId id)
    {
        int lastDot = id.Value.LastIndexOf('.');
        return lastDot < 0 ? id.Value : id.Value[..lastDot];
    }

    /// <summary>
    /// A repository-scoped source figure returns once per repository under one id, and a packet id is unique, so that
    /// repository's entry id ends in the repository id.
    /// </summary>
    public static string ForRepository(string sourceId, MonitoredRepositoryId repositoryId) => $"{sourceId}.{repositoryId.Value}";

    private static string ReadyQueueToken(ReadyQueue queue) => queue switch
    {
        ReadyQueue.Triage => "triage",
        ReadyQueue.Implement => "implement",
        ReadyQueue.Review => "review",
        _ => throw new ArgumentOutOfRangeException(nameof(queue), queue, "Unknown ready queue."),
    };

    private static string ToToken(MissedChangeCategory category) => category switch
    {
        MissedChangeCategory.IssueListing => "issue_listing",
        MissedChangeCategory.Review => "review",
        MissedChangeCategory.Checks => "checks",
        MissedChangeCategory.BranchRules => "branch_rules",
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Unknown missed change category."),
    };
}

/// <summary>
/// A packet entry's stable dotted id, the family it belongs to with its key and the family's definition template
/// (<see cref="MetricTemplate"/>), and which way it improves. The definition stored beside the value is the template
/// rendered with the key.
/// </summary>
internal sealed record PacketEntryDefinition
{
    /// <summary>A single entry: its own family, with an empty key and the whole definition as template.</summary>
    public PacketEntryDefinition(string id, string definition, MetricDirection direction = MetricDirection.None)
        : this(id, EntryFamily.Single(id, definition), direction)
    {
    }

    private PacketEntryDefinition(string id, EntryFamily family, MetricDirection direction)
    {
        Id = id;
        Family = family;
        Direction = direction;
    }

    public string Id { get; }

    public EntryFamily Family { get; }

    public MetricDirection Direction { get; }

    public string Definition => Family.Render();

    /// <summary>An entry of the family <c>&lt;familyPrefix&gt;.*</c> whose id ends in <paramref name="key"/>.</summary>
    public static PacketEntryDefinition Keyed(
        string familyPrefix,
        string key,
        string template,
        MetricDirection direction = MetricDirection.None) =>
        new(
            MetricTemplate.IdOf(familyPrefix, key),
            new EntryFamily(MetricTemplate.FamilyOf(familyPrefix), key, template),
            direction);
}

/// <summary>A family of grouped source figures sharing one id prefix, and its improvement metric group.</summary>
internal sealed record SourceFamily(string Prefix, int Group, bool HasTotal);
