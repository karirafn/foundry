import { ClarificationDecision, ClarificationFeedback, InputPart, InputQuestion } from '../../issues/issue.model';
import { formatCost, formatDuration } from '../../issues/run-stats.format';
import { sentenceCase } from '../../../shared/components/lifecycle-rail/lifecycle-steps';
import { getFailureCategoryDisplay } from '../../../shared/utils/failure-category';

/** One worker run on the Timeline, with the fields of its run summary. */
export interface TimelineRunEntry {
  readonly kind: 'run';
  readonly workerRunId: string;
  readonly role: string;
  readonly runKind: string | null;
  readonly state: string;
  readonly createdAt: string;
  readonly startedAt: string | null;
  readonly endedAt: string | null;
  readonly durationMs: number | null;
  readonly totalCostUsd: number | null;
  readonly inputTokens: number | null;
  readonly outputTokens: number | null;
  readonly model: string | null;
  readonly effort: string | null;
  readonly failureCategory: string | null;
  readonly hasStoredLog: boolean;
  readonly carriedOver: boolean;
  readonly carriedFromRunId: string | null;
  readonly decisions: readonly ClarificationDecision[];
}

export interface TimelineStep {
  readonly state: string;
  readonly cause: string | null;
}

export interface TimelineStepLoop {
  readonly steps: readonly TimelineStep[];
  readonly count: number;
}

/** Consecutive steps Foundry code made with no run between them, all counting toward one Time Bucket. */
export interface TimelineStepsEntry {
  readonly kind: 'steps';
  readonly startedAt: string;
  readonly endedAt: string | null;
  readonly durationMs: number | null;
  /** `claude_working`, `foundry_code`, `waiting` or `you`; null for a state the server does not know. */
  readonly bucket: string | null;
  readonly loops: readonly TimelineStepLoop[];
}

export interface TimelineQuestionRound {
  readonly questions: InputQuestion[];
  readonly askedAt: string;
  readonly answeredAt: string | null;
  readonly input: InputPart[] | null;
}

/** A person's action: `question`, `feedback`, `decided` or `transition`; a newer server may send others. */
export interface TimelinePersonEntry {
  readonly kind: 'person';
  readonly at: string;
  readonly action: string;
  readonly actor: string | null;
  readonly state: string | null;
  readonly cause: string | null;
  readonly question: TimelineQuestionRound | null;
  readonly feedback: ClarificationFeedback | null;
  readonly decisions: readonly ClarificationDecision[];
}

export type TimelineEntry = TimelineRunEntry | TimelineStepsEntry | TimelinePersonEntry;

export interface TimelineRound {
  /** Null for the leading round of runs from before the transition log. */
  readonly number: number | null;
  readonly cause: string | null;
  readonly startedAt: string;
  readonly endedAt: string | null;
  readonly runCount: number;
  readonly totalCostUsd: number;
  readonly current: boolean;
  readonly unrecorded: boolean;
  /** Oldest first. */
  readonly entries: readonly TimelineEntry[];
}

/** Milliseconds per Time Bucket, with Foundry's downtime already subtracted; `downtimeExcludedMs` is what was. */
export interface TimelineTimeBuckets {
  readonly claudeWorking: number;
  readonly foundryCode: number;
  readonly waiting: number;
  readonly you: number;
  readonly downtimeExcludedMs: number;
}

/** `GET /api/issues/{id}/timeline`: rounds newest first, each round's entries oldest first. */
export interface IssueTimeline {
  readonly rounds: readonly TimelineRound[];
  readonly recordedSince: string | null;
  /** Null when the transition log does not cover the issue's life. */
  readonly timeBuckets: TimelineTimeBuckets | null;
  readonly focusRunId: string | null;
}

/** Who held the issue during an entry, which colours its spine segment. */
export type SpineTone = 'claude' | 'code' | 'waiting' | 'you' | 'neutral';

export const SPINE_LABELS: Readonly<Record<SpineTone, string>> = {
  claude: 'Claude',
  code: 'Foundry code',
  waiting: 'Waiting',
  you: 'You',
  neutral: 'Unknown',
};

const BUCKET_TONES: Readonly<Record<string, SpineTone>> = {
  claude_working: 'claude',
  foundry_code: 'code',
  waiting: 'waiting',
  you: 'you',
};

/** A run is Claude and a person entry You; a steps entry takes its served bucket, an unknown one neutral. */
export function spineTone(entry: TimelineEntry): SpineTone {
  switch (entry.kind) {
    case 'run':
      return 'claude';
    case 'person':
      return 'you';
    case 'steps':
      return entry.bucket !== null && Object.hasOwn(BUCKET_TONES, entry.bucket) ? BUCKET_TONES[entry.bucket] : 'neutral';
  }
}

const ROUND_CAUSES: Readonly<Record<string, string>> = {
  first_run: 'Triaged and implemented',
  failed_checks: 'Checks failed',
  review_findings: 'Review findings',
  review_feedback: 'Review feedback',
  rebase_conflict: 'Rebase conflict',
  input_provided: 'Input provided',
  spec_changed: 'Issue description changed',
};

export function roundTitle(round: TimelineRound): string {
  return round.number === null ? 'Before recording' : `Round ${round.number}`;
}

export function roundCause(round: TimelineRound): string {
  if (round.cause !== null && Object.hasOwn(ROUND_CAUSES, round.cause)) {
    return ROUND_CAUSES[round.cause];
  }
  if (round.cause !== null) {
    return sentenceCase(round.cause);
  }
  return round.unrecorded ? 'Unrecorded runs' : 'Round';
}

/** The round's stats as its heading shows them: duration, run count and cost. */
export function roundStats(round: TimelineRound, now: number): readonly string[] {
  const end = round.endedAt === null ? now : Date.parse(round.endedAt);
  return [
    formatDuration(Math.max(0, end - Date.parse(round.startedAt))),
    `${round.runCount} ${round.runCount === 1 ? 'run' : 'runs'}`,
    formatCost(round.totalCostUsd),
  ];
}

const STEP_PHRASES: Readonly<Record<string, string>> = {
  detected: 'Detected',
  queued: 'Queued for implement',
  triage_queued: 'Queued for triage',
  review_queued: 'Queued for review',
  revision_queued: 'Queued for a fix run',
  continuation_queued: 'Queued to continue',
  blocked: 'Blocked',
  triage_blocked: 'Blocked before triage',
  revision_blocked: 'Blocked before the fix run',
  continuation_blocked: 'Blocked before continuing',
  rebase_pending: 'Rebased',
  checks_pending: 'Checks',
  merge_pending: 'Merging',
  review: 'Your review',
  awaiting_input: 'Waiting for your answer',
  unchanged: 'Unchanged',
  completed: 'Resolved',
  failed: 'Failed',
  continuable_failed: 'Failed, can continue',
  revision_failed: 'Fix run failed',
  triage_failed: 'Triage failed',
  review_failed: 'Review failed',
  publish_failed: 'Publish failed',
  publish_blocked: 'Secret detected, nothing pushed',
  branch_diverged: 'Branch diverged',
};

const STEP_CAUSES: Readonly<Record<string, string>> = {
  before_ready: 'before ready',
  catch_up: 'to catch up',
};

function stepPhrase(step: TimelineStep): string {
  const phrase = Object.hasOwn(STEP_PHRASES, step.state) ? STEP_PHRASES[step.state] : sentenceCase(step.state);
  return step.cause !== null && Object.hasOwn(STEP_CAUSES, step.cause) ? `${phrase} ${STEP_CAUSES[step.cause]}` : phrase;
}

function lowerFirst(text: string): string {
  return text.charAt(0).toLowerCase() + text.slice(1);
}

export interface StepsLine {
  readonly text: string;
  /** The repeat count of a single loop that ran more than once; null otherwise. */
  readonly count: number | null;
}

/**
 * A steps entry's one line: each step's phrase in order, joined. A single repeating loop carries its count apart;
 * among several loops each repeating one says its count inline.
 */
export function stepsLine(entry: TimelineStepsEntry): StepsLine {
  const single = entry.loops.length === 1;
  let first = true;
  const phrase = (step: TimelineStep): string => {
    const text = stepPhrase(step);
    const shown = first ? text : lowerFirst(text);
    first = false;
    return shown;
  };
  const joined = entry.loops
    .map((loop) => {
      const text = loop.steps.map(phrase).join(', ');
      return !single && loop.count > 1 ? `${text} ×${loop.count}` : text;
    })
    .join(', ');
  const count = single && entry.loops[0].count > 1 ? entry.loops[0].count : null;
  return { text: joined, count };
}

const RUN_KIND_TITLES: Readonly<Record<string, string>> = {
  fresh: 'Implement',
  continuation: 'Continue',
  review_fix: 'Fix review feedback',
  checks_fix: 'Fix checks',
  conflict_fix: 'Fix rebase conflict',
  input_resume: 'Resume with input',
  findings_fix: 'Fix review findings',
};

const ROLE_TITLES: Readonly<Record<string, string>> = {
  triage: 'Triage',
  implement: 'Implement',
  review: 'Review',
  postmortem: 'Post-mortem',
  retrospective: 'Retrospective',
};

export function runTitle(entry: Pick<TimelineRunEntry, 'role' | 'runKind'>): string {
  if (entry.role === 'implement' && entry.runKind !== null && Object.hasOwn(RUN_KIND_TITLES, entry.runKind)) {
    return RUN_KIND_TITLES[entry.runKind];
  }
  return Object.hasOwn(ROLE_TITLES, entry.role) ? ROLE_TITLES[entry.role] : sentenceCase(entry.role);
}

export type OutcomeTone = 'success' | 'error' | 'warning' | 'neutral' | 'working';

export interface RunOutcome {
  readonly label: string;
  readonly tone: OutcomeTone;
}

const RUN_OUTCOMES: Readonly<Record<string, RunOutcome>> = {
  starting: { label: 'Starting', tone: 'working' },
  running: { label: 'Running', tone: 'working' },
  publishing: { label: 'Publishing', tone: 'working' },
  publish_failed: { label: 'Publish failed', tone: 'error' },
  publish_blocked: { label: 'Secret detected', tone: 'warning' },
  completed: { label: 'Completed', tone: 'success' },
  failed: { label: 'Failed', tone: 'error' },
};

export function runOutcome(entry: Pick<TimelineRunEntry, 'state' | 'failureCategory'>): RunOutcome {
  const known = Object.hasOwn(RUN_OUTCOMES, entry.state) ? RUN_OUTCOMES[entry.state] : null;
  if (known === null) {
    return { label: sentenceCase(entry.state), tone: 'neutral' };
  }
  if (entry.state === 'failed' && entry.failureCategory !== null) {
    const category = getFailureCategoryDisplay(entry.failureCategory)?.label ?? sentenceCase(entry.failureCategory);
    return { label: `Failed: ${category}`, tone: 'error' };
  }
  return known;
}

/** The run's duration: served once it ends, else the time since it started (or was created). */
export function runDurationMs(entry: TimelineRunEntry, now: number): number {
  if (entry.durationMs !== null) {
    return entry.durationMs;
  }
  const start = Date.parse(entry.startedAt ?? entry.createdAt);
  const end = entry.endedAt === null ? now : Date.parse(entry.endedAt);
  return Math.max(0, end - start);
}

/** Model, duration and cost, as the closed run line shows them; absent values are left out. */
export function runMeta(entry: TimelineRunEntry, now: number): readonly string[] {
  const meta: string[] = [];
  if (entry.model !== null) {
    meta.push(entry.model);
  }
  meta.push(formatDuration(runDurationMs(entry, now)));
  if (entry.totalCostUsd !== null) {
    meta.push(formatCost(entry.totalCostUsd));
  }
  return meta;
}

export function stepsDuration(entry: TimelineStepsEntry, now: number): string {
  const ms = entry.durationMs ?? Math.max(0, now - Date.parse(entry.startedAt));
  return entry.durationMs === null ? `${formatDuration(ms)} so far` : formatDuration(ms);
}

/** The person entry's title by its action; an unknown action is named from its token. */
export function personTitle(entry: TimelinePersonEntry): string {
  switch (entry.action) {
    case 'question':
      return entry.question?.answeredAt === null ? 'Questions waiting for your answer' : 'Questions answered';
    case 'feedback':
      return 'Review feedback';
    case 'decided':
      return 'Decided without asking';
    case 'transition':
      return entry.state === null ? 'Your action' : (Object.hasOwn(STEP_PHRASES, entry.state)
        ? STEP_PHRASES[entry.state]
        : sentenceCase(entry.state));
    default:
      return sentenceCase(entry.action);
  }
}

/** Every run on the Timeline, newest round first, each round's runs oldest first. */
export function timelineRuns(timeline: IssueTimeline): readonly TimelineRunEntry[] {
  return timeline.rounds.flatMap((r) => r.entries.filter((e): e is TimelineRunEntry => e.kind === 'run'));
}

export const RUN_FRAGMENT_PREFIX = 'run-';

export function runAnchorId(workerRunId: string): string {
  return `${RUN_FRAGMENT_PREFIX}${workerRunId}`;
}

/** The run a `#run-<id>` fragment names; null for any other fragment. */
export function runIdFromFragment(fragment: string | null): string | null {
  if (fragment === null || !fragment.startsWith(RUN_FRAGMENT_PREFIX)) {
    return null;
  }
  const id = fragment.slice(RUN_FRAGMENT_PREFIX.length);
  return id.length > 0 ? id : null;
}
