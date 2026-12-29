import { IssueStage, IssueSummary, RunKind } from '../issues/issue.model';
import { formatMergeSkippedReason } from '../issues/merge-outcome.format';
import { formatReviewSkippedReason } from '../issues/review-outcome.format';
import { RepositorySummary } from '../settings/repositories/repository.model';
import { LastAudit } from '../suggestions/audit-strip/audit-schedule.model';
import { stepCopy } from '../../shared/components/lifecycle-rail/lifecycle-steps';
import { formatElapsed } from '../../shared/utils/agent-activity-format';
import { currentStep } from '../issues/lifecycle.model';
import { getFailureCategoryDisplay } from '../../shared/utils/failure-category';
import {
  checksUrl,
  providerDisplayName,
  providerTerminology,
} from '../../shared/utils/provider.util';

/** The stages the board shows; a completed (`done`) issue leaves the board. */
export type BoardStage = Exclude<IssueStage, 'done'>;

/** Stage names, in flow order; the stage chip marks a card's position among them. */
export const STAGE_LABELS: Readonly<Record<BoardStage, string>> = {
  triage: 'Triage',
  implement: 'Implement',
  review: 'Review',
  merge: 'Merge',
};

export const STAGE_ORDER: readonly BoardStage[] = ['triage', 'implement', 'review', 'merge'];

/** The label that starts work on an issue; the backend constant `WebhookRelevance.TriggerLabel`. */
export const TRIGGER_LABEL = 'foundry';

export type ReasonTone = 'error' | 'warning' | 'ready' | 'neutral';

export interface NeedsReason {
  readonly label: string;
  readonly tone: ReasonTone;
}

/** The groups, in the order the page shows them. */
export type BoardGroup = 'needs' | 'started' | 'queue';

interface ItemBase {
  readonly issue: IssueSummary;
  /** Null when the server sent a stage this dashboard does not know; the row is still shown. */
  readonly stage: BoardStage | null;
}

export interface NeedsItem extends ItemBase {
  readonly band: 'needs';
  readonly reason: NeedsReason;
  /** One line on what the person is needed for. */
  readonly explanation: string;
  /** Distinct issues of the same repository that wait on blockers and name this issue, directly or through other such issues. */
  readonly holdsUp: number;
}

/** An issue whose first worker run was claimed and that needs no person; it keeps its place by `startedAt`. */
export interface StartedItem extends ItemBase {
  readonly band: 'started';
  readonly runKind: RunKind | null;
}

/**
 * Where a queue row stands: a dispatch position, no position yet (detected, eligible), held by a
 * repository that can't be worked on (ineligible or unreachable), or waiting on blockers.
 */
export type QueueSlot =
  | { readonly kind: 'position'; readonly position: number }
  | { readonly kind: 'detected' }
  | { readonly kind: 'ineligible' }
  | { readonly kind: 'blocked' };

export interface QueueItem extends ItemBase {
  readonly band: 'queue';
  readonly runKind: RunKind | null;
  readonly slot: QueueSlot;
}

export type BoardItem = NeedsItem | StartedItem | QueueItem;

/** An audit waiting for a Worker Slot: the Queue's last row, after every queued issue. */
export interface AuditQueueItem {
  readonly band: 'queue';
  /** When it was requested; it has waited since. */
  readonly startedAt: string;
  readonly sourceHost: string | null;
}

/** An audit holding a Worker Slot: the Started group's last row, keyed by its run. */
export interface AuditStartedItem {
  readonly band: 'started';
  readonly workerRunId: string;
  readonly claimedAt: string | null;
}

/** The audit as the board places it. Not an issue item: it has no issue, and at most one exists. */
export type AuditItem = AuditQueueItem | AuditStartedItem;

/** The placement key of the audit's row, beside the issue ids; it is no issue id, which are GUIDs. */
export const AUDIT_KEY = 'audit';

/** Where the latest audit shows: Queue while requested, Started once claimed; an ended audit leaves the board. */
export function auditItem(audit: LastAudit | null): AuditItem | null {
  switch (audit?.status) {
    case 'requested':
      return { band: 'queue', startedAt: audit.startedAt, sourceHost: audit.sourceHost };
    case 'claimed':
    case 'running':
      // The claim sets the run id; without one there is no run to show.
      return audit.workerRunId === null
        ? null
        : { band: 'started', workerRunId: audit.workerRunId, claimedAt: audit.claimedAt };
    default:
      return null;
  }
}

/** One repository that holds queued issues because it can't be worked on. */
export interface RepoAlert {
  readonly repositoryId: string;
  readonly slug: string;
  readonly heldCount: number;
  /** The first violation's server-written description; null when the repository list lacks it. */
  readonly firstViolation: string | null;
  /** How many violations follow the first. */
  readonly moreViolations: number;
}

export interface BoardGroups {
  readonly alerts: readonly RepoAlert[];
  readonly needs: readonly NeedsItem[];
  readonly started: readonly StartedItem[];
  readonly queue: readonly QueueItem[];
  readonly audit: AuditItem | null;
}

/** The lists that hold issue items, keyed by group. */
export const ITEM_BANDS: readonly BoardGroup[] = ['needs', 'started', 'queue'];

/** Which needs reason applies, so the row's action follows it. */
type NeedsKey =
  | 'needs_answers'
  | 'no_changes'
  | 'failed'
  | 'triage_failed'
  | 'review_failed'
  | 'publish_failed'
  | 'publish_blocked'
  | 'branch_diverged'
  | 'needs_you'
  | 'checks_red'
  | 'infra_failed'
  | 'review_skipped'
  | 'merge_skipped'
  | 'pr_draft'
  | 'pr_ready'
  | 'marking_ready';

interface ReasonCopy extends NeedsReason {
  readonly key: NeedsKey;
  readonly explanation: (issue: IssueSummary) => string;
}

function failedRole(issue: IssueSummary): string {
  if (issue.state === 'triage_failed' || issue.stage === 'triage') {
    return 'Triage';
  }
  return issue.state === 'review_failed' || issue.stage === 'review' ? 'Review' : 'Implement';
}

function failedExplanation(issue: IssueSummary): string {
  const role = failedRole(issue);
  const classification = issue.failureClassification;
  if (!classification) {
    return 'The run failed';
  }
  const label =
    getFailureCategoryDisplay(classification)?.label ?? classification.replaceAll('_', ' ');
  return `${role} run failed: ${label.toLowerCase()}`;
}

const FAILED: ReasonCopy = {
  key: 'failed',
  label: 'Failed',
  tone: 'error',
  explanation: failedExplanation,
};

const STATE_REASONS: Readonly<Partial<Record<IssueSummary['state'], ReasonCopy>>> = {
  awaiting_input: {
    key: 'needs_answers',
    label: 'Needs answers',
    tone: 'warning',
    explanation: (issue) =>
      issue.questionPostStatus === 'pending'
        ? 'Posting questions…'
        : 'Questions are waiting for your answers',
  },
  unchanged: {
    key: 'no_changes',
    label: 'No changes',
    tone: 'neutral',
    explanation: () => 'The run made no changes',
  },
  failed: FAILED,
  continuable_failed: FAILED,
  revision_failed: FAILED,
  triage_failed: { ...FAILED, key: 'triage_failed' },
  review_failed: {
    key: 'review_failed',
    label: 'Review failed',
    tone: 'warning',
    explanation: failedExplanation,
  },
  publish_failed: {
    key: 'publish_failed',
    label: 'Publish failed',
    tone: 'error',
    explanation: () => "Foundry couldn't push the run's commits",
  },
  publish_blocked: {
    key: 'publish_blocked',
    label: 'Publish blocked',
    tone: 'error',
    explanation: () => 'A secret was found, so nothing was pushed',
  },
  branch_diverged: {
    key: 'branch_diverged',
    label: 'Branch diverged',
    tone: 'warning',
    explanation: () => "The branch moved; the run's work is on a side branch",
  },
};

// A state the server marks as needing action that this table doesn't name yet still reads as such.
const NEEDS_YOU: ReasonCopy = {
  key: 'needs_you',
  label: 'Needs you',
  tone: 'neutral',
  explanation: () => "Open to see what's needed",
};

// Two names fit the row's second line; the rest are counted, and the issue page lists them all.
function checksRedExplanation(issue: IssueSummary): string {
  const names = issue.failingCheckNames ?? [];
  if (names.length === 0) {
    return 'Checks failed';
  }
  const shown = names.slice(0, 2).join(', ');
  const more = names.length > 2 ? ` +${names.length - 2} more` : '';
  return `${shown}${more} failed`;
}

const CHECKS_RED: ReasonCopy = {
  key: 'checks_red',
  label: 'Checks red',
  tone: 'error',
  explanation: checksRedExplanation,
};

// Warning, not error: no job ran the code, so nothing is known to be wrong with it; the person retries CI.
const INFRA_FAILED: ReasonCopy = {
  key: 'infra_failed',
  label: "CI couldn't run",
  tone: 'warning',
  explanation: (issue) =>
    `CI failed before running any code; retry it on ${providerDisplayName(issue.providerType ?? '') || 'the provider'}`,
};

function mergeSkippedExplanation(issue: IssueSummary): string {
  const reason = formatMergeSkippedReason(issue.mergeSkippedReason);
  return reason !== null
    ? `Checks passed; Foundry didn't merge: ${reason}`
    : "Checks passed; Foundry didn't merge";
}

function reviewSkippedExplanation(issue: IssueSummary): string {
  const reason = formatReviewSkippedReason(issue.reviewSkippedReason);
  return reason !== null
    ? `Checks passed; the review didn't finish: ${reason}`
    : "Checks passed; the review didn't finish";
}

// Warning: the reviewer never judged the pull request, so a person reviews it unaided or retries.
const REVIEW_SKIPPED: ReasonCopy = {
  key: 'review_skipped',
  label: 'Review skipped',
  tone: 'warning',
  explanation: reviewSkippedExplanation,
};

const MERGE_SKIPPED: ReasonCopy = {
  key: 'merge_skipped',
  label: 'Merge skipped',
  tone: 'warning',
  explanation: mergeSkippedExplanation,
};

function prAbbrev(issue: IssueSummary): string {
  return providerTerminology(issue.providerType ?? 'github').prAbbrev;
}

// Foundry failed open to review without marking the pull request ready (ADR 0120). An absent field (an older server)
// reads as marked, so it keeps the earlier copy.
function prStillDraft(issue: IssueSummary): ReasonCopy | null {
  if (issue.pullRequestMarkedReady !== false) {
    return null;
  }
  return {
    key: 'pr_draft',
    label: `${prAbbrev(issue)} still a draft`,
    tone: 'warning',
    explanation: () =>
      `Foundry could not mark it ready. Mark it ready on ${providerDisplayName(issue.providerType ?? '') || 'the provider'}.`,
  };
}

function reasonCopy(issue: IssueSummary): ReasonCopy {
  if (issue.state === 'mark_ready_pending') {
    return {
      key: 'marking_ready',
      label: `Marking ${prAbbrev(issue)} ready`,
      tone: 'neutral',
      explanation: () =>
        `Foundry is marking the ${providerTerminology(issue.providerType ?? 'github').pullRequest.toLowerCase()} ready`,
    };
  }
  if (issue.state === 'review') {
    if (issue.checksOutcome === 'still_failing') {
      return CHECKS_RED;
    }
    if (issue.checksOutcome === 'infrastructure_failed') {
      return INFRA_FAILED;
    }
    if (issue.reviewOutcome === 'skipped') {
      return REVIEW_SKIPPED;
    }
    if (issue.mergeOutcome === 'skipped') {
      return MERGE_SKIPPED;
    }
    const draft = prStillDraft(issue);
    if (draft !== null) {
      return draft;
    }
    return {
      key: 'pr_ready',
      label: `${prAbbrev(issue)} ready`,
      tone: 'ready',
      explanation: () => 'Ready for your review',
    };
  }
  return STATE_REASONS[issue.state] ?? NEEDS_YOU;
}

/** Why the issue needs a person, or null when it doesn't. */
export function needsReason(issue: IssueSummary): NeedsReason | null {
  if (!issue.needsAction) {
    return null;
  }
  const { label, tone } = reasonCopy(issue);
  return { label, tone };
}

/** A merged issue is not complete until its post-mortem ends, so its row stays on the board. */
export function awaitsPostmortem(issue: IssueSummary): boolean {
  return issue.state === 'completed' && issue.awaitsPostmortem === true;
}

export function isBoardStage(stage: IssueStage | null): stage is BoardStage {
  return stage !== null && stage !== 'done';
}

/**
 * The group an issue belongs in, from the server's facts only: Needs you for an issue that needs a
 * person, Started once its first run was claimed, otherwise Queue.
 */
export function groupFor(issue: IssueSummary): BoardGroup {
  // A failed review run waits for its automatic retry with no worker, step or queue slot, so it
  // shows with the failures, as every other auto-retryable failed state does, rather than vanish.
  if (issue.needsAction || issue.state === 'review_failed') {
    return 'needs';
  }
  if (awaitsPostmortem(issue)) {
    return 'started';
  }
  return issue.startedAt == null ? 'queue' : 'started';
}

function isHeldByRepository(issue: IssueSummary): boolean {
  return (
    issue.repositoryEligibilityStatus === 'ineligible' ||
    issue.repositoryEligibilityStatus === 'unreachable'
  );
}

const TONE_RANK: Readonly<Record<ReasonTone, number>> = {
  error: 0,
  warning: 1,
  ready: 2,
  neutral: 3,
};

function since(timestamp: string): number {
  const ms = Date.parse(timestamp);
  return Number.isNaN(ms) ? Number.POSITIVE_INFINITY : ms;
}

/** Longest waiting first, then by issue number. */
function compareWaiting(a: NeedsItem, b: NeedsItem): number {
  return (
    since(a.issue.enteredStateAt) - since(b.issue.enteredStateAt) ||
    a.issue.issueNumber - b.issue.issueNumber
  );
}

// Most issues held up first, so a row that frees work leads; then tone, so a failure never sits below ready PRs; then longest waiting.
function compareNeeds(a: NeedsItem, b: NeedsItem): number {
  return (
    b.holdsUp - a.holdsUp ||
    TONE_RANK[a.reason.tone] - TONE_RANK[b.reason.tone] ||
    compareWaiting(a, b)
  );
}

/** Walks the blocked issues breadth-first from `root`; the visited set ends cycles and never holds `root`. */
function countHeldUp(
  root: IssueSummary,
  waiting: ReadonlyMap<string, readonly IssueSummary[]>,
): number {
  const visited = new Set<string>([root.id]);
  let reached: readonly number[] = [root.issueNumber];
  while (reached.length > 0) {
    const next: number[] = [];
    for (const number of reached) {
      for (const held of waiting.get(`${root.repositoryId}#${number}`) ?? []) {
        if (!visited.has(held.id)) {
          visited.add(held.id);
          next.push(held.issueNumber);
        }
      }
    }
    reached = next;
  }
  return visited.size - 1;
}

/** Waiting issues keyed by "repositoryId#blockerNumber". */
function indexWaiting(issues: readonly IssueSummary[]): Map<string, IssueSummary[]> {
  const index = new Map<string, IssueSummary[]>();
  for (const issue of issues) {
    if (!issue.waitsOnBlockers) {
      continue;
    }
    for (const blocker of new Set(issue.blockedBy ?? [])) {
      const key = `${issue.repositoryId}#${blocker}`;
      index.set(key, [...(index.get(key) ?? []), issue]);
    }
  }
  return index;
}

// Started rows keep their place by first claim; a tie or an unparseable value falls back to the issue number.
function compareStarted(a: StartedItem, b: StartedItem): number {
  return (
    since(a.issue.startedAt ?? '') - since(b.issue.startedAt ?? '') ||
    a.issue.issueNumber - b.issue.issueNumber
  );
}

// Queue order (ADR 0067): dispatch positions, then rows with no position yet, then rows held by
// their repository, then rows waiting on blockers; each group keeps the server's array order (sort is stable).
const SLOT_RANK: Readonly<Record<QueueSlot['kind'], number>> = {
  position: 0,
  detected: 1,
  ineligible: 2,
  blocked: 3,
};

function compareQueue(a: QueueItem, b: QueueItem): number {
  const rank = SLOT_RANK[a.slot.kind] - SLOT_RANK[b.slot.kind];
  if (rank !== 0 || a.slot.kind !== 'position' || b.slot.kind !== 'position') {
    return rank;
  }
  return a.slot.position - b.slot.position;
}

function queueSlot(issue: IssueSummary, positions: ReadonlyMap<string, number>): QueueSlot {
  if (issue.waitsOnBlockers) {
    return { kind: 'blocked' };
  }
  if (isHeldByRepository(issue)) {
    return { kind: 'ineligible' };
  }
  const position = positions.get(issue.id);
  return position === undefined ? { kind: 'detected' } : { kind: 'position', position };
}

/** One alert per repository whose eligibility is `ineligible` and that holds queued issues. */
function buildAlerts(
  queue: readonly QueueItem[],
  repositories: readonly RepositorySummary[],
): RepoAlert[] {
  const held = new Map<string, QueueItem[]>();
  for (const item of queue) {
    if (item.slot.kind === 'blocked' || item.issue.repositoryEligibilityStatus !== 'ineligible') {
      continue;
    }
    const items = held.get(item.issue.repositoryId) ?? [];
    items.push(item);
    held.set(item.issue.repositoryId, items);
  }
  return [...held].map(([repositoryId, items]) => {
    // Joined by id: slugs are not unique across accounts on the same provider.
    const repository = repositories.find((r) => r.id === repositoryId);
    const violations = repository?.eligibility?.violations ?? [];
    return {
      repositoryId,
      slug: repository?.slug ?? items[0].issue.repositorySlug,
      heldCount: items.length,
      firstViolation: violations[0]?.description ?? null,
      moreViolations: Math.max(0, violations.length - 1),
    };
  });
}

/**
 * Places the issues in groups. `dispatchQueueIds` is the dispatchable queue in dispatch order; a
 * row's position is its index there. `repositories` supplies the repository alerts' violations.
 * `audit` is the latest audit's snapshot, placed by `auditItem`.
 */
export function buildBoardGroups(
  issues: readonly IssueSummary[],
  dispatchQueueIds: readonly string[],
  repositories: readonly RepositorySummary[],
  audit: LastAudit | null = null,
): BoardGroups {
  const positions = new Map<string, number>(dispatchQueueIds.map((id, i) => [id, i + 1]));
  const needs: NeedsItem[] = [];
  const started: StartedItem[] = [];
  const queue: QueueItem[] = [];
  const waiting = indexWaiting(issues);

  for (const issue of issues) {
    const awaiting = awaitsPostmortem(issue);
    if (issue.stage === 'done' && !awaiting) {
      continue;
    }
    // The done stage is not a board stage; an awaiting row shows its lifecycle bar instead.
    const stage = issue.stage === 'done' ? null : issue.stage;
    const band = groupFor(issue);
    switch (band) {
      case 'needs': {
        const { label, tone, explanation } = reasonCopy(issue);
        needs.push({
          band,
          issue,
          stage,
          reason: { label, tone },
          explanation: explanation(issue),
          holdsUp: countHeldUp(issue, waiting),
        });
        break;
      }
      case 'started':
        started.push({ band, issue, stage, runKind: issue.runKind });
        break;
      case 'queue':
        queue.push({
          band,
          issue,
          stage,
          runKind: issue.runKind,
          slot: queueSlot(issue, positions),
        });
        break;
    }
  }

  const orderedQueue = queue.sort(compareQueue);
  return {
    alerts: buildAlerts(orderedQueue, repositories),
    needs: needs.sort(compareNeeds),
    started: started.sort(compareStarted),
    queue: orderedQueue,
    audit: auditItem(audit),
  };
}

/** The numbers an issue waits on, as "Blocked by #1618" or "Blocked by #1618 +1"; "Waiting on blockers" when none are served. */
export function blockedMarker(issue: IssueSummary): string {
  const blockers = issue.blockedBy ?? [];
  if (blockers.length === 0) {
    return 'Waiting on blockers';
  }
  const more = blockers.length > 1 ? ` +${blockers.length - 1}` : '';
  return `Blocked by #${blockers[0]}${more}`;
}

/**
 * The row's marker: what it waits on, or the current step with the time in this state. A queue row
 * held by its repository or not yet placed keeps its own wording.
 */
export function rowMarker(item: StartedItem | QueueItem, now: number): string {
  if (item.issue.waitsOnBlockers) {
    return blockedMarker(item.issue);
  }
  if (item.band === 'queue') {
    switch (item.slot.kind) {
      case 'detected':
        return 'Detected';
      case 'ineligible':
        return 'Repo ineligible';
    }
  }
  const current = currentStep(item.issue.lifecycle);
  const fallback = item.band === 'started' ? 'In progress' : 'Queued';
  const text = current === null ? fallback : stepDoing(current.step, item.issue);
  return `${text} · ${formatElapsed(now - Date.parse(item.issue.enteredStateAt))}`;
}

// The rail's copy says "pull request" for every provider; a row names the provider's own term.
function stepDoing(step: string, issue: IssueSummary): string {
  return step === 'mark_ready' ? `Marking ${prAbbrev(issue)} ready` : stepCopy(step).doing;
}

/** The last segment of a repository slug: `acme/isal-monitoring` → `isal-monitoring`. */
export function repoName(slug: string): string {
  const segments = slug.split('/');
  return segments[segments.length - 1] || slug;
}

/** The actions a Needs you row runs in place; a subset of what the issue page offers. */
export type RowActionKind =
  'retry_issue' | 'retry_triage' | 'retry_review' | 'fix_checks' | 'retry_publish' | 'retry_post';

/**
 * The one primary control a Needs you row carries: a provider link opened in a new tab, an action
 * run through IssueActionsService, or `open`, which opens the issue page for actions that need its context.
 * `ariaLabel` starts with the visible label.
 */
export type RowActionSpec =
  | {
      readonly kind: 'link';
      readonly label: string;
      readonly ariaLabel: string;
      readonly href: string;
    }
  | {
      readonly kind: 'action';
      readonly label: string;
      readonly pendingLabel: string;
      readonly ariaLabel: string;
      readonly action: RowActionKind;
    }
  | { readonly kind: 'open'; readonly label: string; readonly ariaLabel: string };

function providerLink(
  issue: IssueSummary,
  label: string,
  purpose: string,
  href: string,
): RowActionSpec {
  const provider = providerDisplayName(issue.providerType ?? 'github');
  return {
    kind: 'link',
    label,
    ariaLabel: `${label} ${purpose} #${issue.issueNumber} (opens ${provider} in a new tab)`,
    href,
  };
}

function rowRun(
  issue: IssueSummary,
  action: RowActionKind,
  label: string,
  pendingLabel: string,
  ariaLabel: string,
): RowActionSpec {
  return {
    kind: 'action',
    label,
    pendingLabel,
    ariaLabel: `${ariaLabel} #${issue.issueNumber}`,
    action,
  };
}

/** The row's primary control for its needs reason, or null when the reason has none. */
export function rowAction(item: NeedsItem): RowActionSpec | null {
  const issue = item.issue;
  switch (reasonCopy(issue).key) {
    case 'pr_ready':
    case 'pr_draft':
    case 'merge_skipped': {
      if (!issue.pullRequestUrl) {
        return null;
      }
      const label = `Open ${prAbbrev(issue)}`;
      return providerLink(issue, label, 'for issue', issue.pullRequestUrl);
    }
    case 'review_skipped':
      return rowRun(issue, 'retry_review', 'Retry review', 'Retrying…', 'Retry review for issue');
    case 'failed':
    case 'no_changes':
      return rowRun(issue, 'retry_issue', 'Retry', 'Retrying…', 'Retry issue');
    case 'triage_failed':
      return rowRun(issue, 'retry_triage', 'Retry triage', 'Retrying…', 'Retry triage for issue');
    case 'publish_failed':
      return rowRun(
        issue,
        'retry_publish',
        'Retry publish',
        'Retrying publish…',
        'Retry publish for issue',
      );
    case 'needs_answers':
      switch (issue.questionPostStatus) {
        case 'posted':
          return providerLink(
            issue,
            'Answer',
            'questions for issue',
            issue.questionCommentUrl || issue.url,
          );
        case 'failed':
          return rowRun(
            issue,
            'retry_post',
            'Retry post',
            'Retrying post…',
            'Retry post for issue',
          );
        default:
          return null;
      }
    case 'publish_blocked':
    case 'branch_diverged':
      return { kind: 'open', label: 'Review', ariaLabel: `Review issue #${issue.issueNumber}` };
    case 'checks_red':
      return rowRun(issue, 'fix_checks', 'Fix checks', 'Fixing…', 'Fix checks for issue');
    case 'infra_failed':
      return issue.pullRequestUrl
        ? providerLink(issue, 'Open checks', 'for issue', checksUrl(issue.pullRequestUrl))
        : null;
    case 'review_failed':
    case 'needs_you':
    case 'marking_ready':
      return null;
  }
}

/** "{n} item(s)" for a band heading's screen-reader count. */
export function countWords(count: number, noun: string): string {
  return `${count} ${noun}${count === 1 ? '' : 's'}`;
}
