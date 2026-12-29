import {
  IssueDetail,
  IssueKind,
  IssueKindClassification,
  IssueSummary,
  RunStats,
} from '../../issues/issue.model';
import { WorkerRunDetail } from '../../workers/worker-run.model';
import { MAX_CHECKS_FIX_ATTEMPTS, MAX_REBASE_CONFLICT_ATTEMPTS } from '../../../shared/utils/issue-state';
import { rebaseOutcomeLabel } from '../../issues/rebase-outcome.format';
import { describeTokenTotal, formatCompactTokenTotal, formatDuration, formatTokenTotal } from '../../issues/run-stats.format';
import { siblingIssueUrl } from '../../../shared/utils/provider.util';
import { IssueTimeline, SpineTone, TimelineTimeBuckets } from '../timeline/timeline.model';

const SHORT_SHA_LENGTH = 7;

const KIND_LABELS: Readonly<Record<IssueKind, string>> = {
  feature: 'Feature',
  bug: 'Bug',
  refactor: 'Refactor',
  documentation: 'Documentation',
};

const KIND_SOURCE_NOTES: Readonly<Record<IssueKindClassification['source'], string>> = {
  labelled: 'From label',
  triaged: 'From triage',
  unclassified: 'No kind label, and triage has not classified it',
};

export interface IssueLink {
  readonly label: string;
  /** An in-app `/issues/<id>` route when the issue is on the loaded list. */
  readonly route: string | null;
  /** Raw provider URL, passed through `safeHref` by the template; used when there is no route. */
  readonly href: string | null;
  readonly reason: string | null;
}

/** One row of a side-column group. Each type renders its own way; rows with no value are never built. */
export type SideRow =
  | { readonly type: 'text'; readonly key: string; readonly value: string; readonly mono: boolean }
  | {
      readonly type: 'link';
      readonly key: string;
      readonly label: string;
      /** Raw; the template passes it through `safeHref`. */
      readonly href: string | null;
      readonly mono: boolean;
      readonly title: string | null;
    }
  | { readonly type: 'date'; readonly key: string; readonly iso: string }
  | {
      readonly type: 'kind';
      readonly key: string;
      readonly label: string;
      readonly known: boolean;
      readonly sourceNote: string;
      /** The sentence beside the Triage differs chip; null when triage agrees with the label. */
      readonly triageDiffers: string | null;
    }
  | {
      readonly type: 'demand';
      readonly key: string;
      readonly tier: 'Routine' | 'Demanding';
      readonly tone: 'neutral' | 'warning';
      readonly escalated: boolean;
      readonly reason: string | null;
    }
  | { readonly type: 'labels'; readonly key: string; readonly labels: readonly string[] }
  | { readonly type: 'issues'; readonly key: string; readonly issues: readonly IssueLink[] };

function text(key: string, value: string | null | undefined, mono = false): SideRow | null {
  return value ? { type: 'text', key, value, mono } : null;
}

function date(key: string, iso: string | null | undefined): SideRow | null {
  return iso ? { type: 'date', key, iso } : null;
}

function attempts(key: string, count: number | null | undefined, cap: number): SideRow | null {
  return count ? text(key, `${count} of ${cap}`) : null;
}

function present(rows: readonly (SideRow | null)[]): readonly SideRow[] {
  return rows.filter((row): row is SideRow => row !== null);
}

const CHECKS_LABELS: Readonly<Record<string, string>> = {
  passed: 'Passed',
  none_detected: 'None detected',
  unfinished: 'Unfinished',
  still_failing: 'Failing',
  infrastructure_failed: 'Could not run',
  unreadable: 'Unreadable',
};

// A checks run on the detail means Foundry ran the checks itself instead of the provider's CI (ADR 0146).
function checksLabel(outcome: string | null | undefined, runByFoundry: boolean): string | null {
  if (!outcome) {
    return null;
  }
  const label = Object.hasOwn(CHECKS_LABELS, outcome) ? CHECKS_LABELS[outcome] : outcome;
  return runByFoundry ? `${label}, run by Foundry` : label;
}

function statusLabel(summary: IssueSummary | null, pullRequestUrl: string | null): string | null {
  if (pullRequestUrl === null) {
    return null;
  }
  if (summary?.pullRequestMerged === true) {
    return 'Merged';
  }
  return summary?.pullRequestMerged === false ? 'Closed without merging' : 'Open';
}

/** The Merge request group's rows, in the order they read; a row with no value is left out. */
export function mergeRequestRows(
  detail: IssueDetail,
  run: WorkerRunDetail | null,
  summary: IssueSummary | null,
): readonly SideRow[] {
  const s = detail.stateDetails;
  const publish = run?.publish ?? null;
  const pullRequestUrl = summary?.pullRequestUrl ?? publish?.pullRequestUrl ?? null;
  return present([
    text('Status', statusLabel(summary, pullRequestUrl)),
    text('Branch', s?.branchName, true),
    publish === null
      ? null
      : {
          type: 'link',
          key: 'Head',
          label: publish.headSha.slice(0, SHORT_SHA_LENGTH),
          href: publish.headCommitUrl,
          mono: true,
          title: publish.headSha,
        },
    pullRequestUrl === null
      ? null
      : { type: 'link', key: 'Link', label: '', href: pullRequestUrl, mono: false, title: null },
    text('Checks', checksLabel(summary?.checksOutcome ?? s?.checksOutcome, (detail.checksRun ?? null) !== null)),
    attempts('Checks fixes', s?.checksFixAttempts, MAX_CHECKS_FIX_ATTEMPTS),
    attempts('Conflict fixes', s?.rebaseConflictAttempts, MAX_REBASE_CONFLICT_ATTEMPTS),
    text('Rebase', rebaseOutcomeLabel(s?.rebaseOutcome, s?.rebaseSkippedReason)),
    date('Feedback cutoff', s?.feedbackCutoffAt),
    date('Failed at', s?.failedAt),
    date('Completed', s?.completedAt),
  ]);
}

function kindLabel(kind: string | null): string {
  if (kind === null) {
    return 'Unclassified';
  }
  return KIND_LABELS[kind as IssueKind] ?? kind;
}

/** The kind as it reads mid-sentence, e.g. "a refactor" or "documentation". */
function kindPhrase(kind: string): string {
  const lower = kindLabel(kind).toLowerCase();
  return kind === 'documentation' ? lower : `a ${lower}`;
}

function kindRow(kind: IssueKindClassification): SideRow {
  const known = kind.source !== 'unclassified';
  return {
    type: 'kind',
    key: 'Kind',
    label: known ? kindLabel(kind.kind) : 'Unclassified',
    known,
    sourceNote: KIND_SOURCE_NOTES[kind.source] ?? '',
    triageDiffers: kind.conflictingTriageKind
      ? `Triage read it as ${kindPhrase(kind.conflictingTriageKind)}. The label decides; nothing changes.`
      : null,
  };
}

// Triage writes `none` when no demanding trigger applies.
const NO_TRIGGER_REASON = 'none';

function demandReason(reason: string | null): string | null {
  const trimmed = reason?.trim() ?? '';
  if (trimmed === '') {
    return null;
  }
  return trimmed.toLowerCase() === NO_TRIGGER_REASON ? 'No trigger made it demanding' : trimmed;
}

function demandRow(d: IssueDetail): SideRow | null {
  if (d.implementDemand === null) {
    return null;
  }
  const demanding = d.implementDemand === 'demanding';
  return {
    type: 'demand',
    key: 'Demand',
    tier: demanding ? 'Demanding' : 'Routine',
    tone: demanding ? 'warning' : 'neutral',
    escalated: d.demandEscalated,
    reason: demandReason(d.demandReason),
  };
}

/** The Classification group's rows: kind, implement demand, labels, author. */
export function classificationRows(detail: IssueDetail): readonly SideRow[] {
  return present([
    detail.kind ? kindRow(detail.kind) : null,
    demandRow(detail),
    detail.labels.length > 0 ? { type: 'labels', key: 'Labels', labels: detail.labels } : null,
    text('Author', detail.author),
  ]);
}

function issueLink(
  number: number,
  reason: string | null,
  summary: IssueSummary | null,
  known: readonly Pick<IssueSummary, 'id' | 'issueNumber' | 'repositorySlug'>[],
): IssueLink {
  const match = known.find(
    (i) => i.issueNumber === number && (summary === null || i.repositorySlug === summary.repositorySlug),
  );
  return {
    label: `#${number}`,
    route: match === undefined ? null : `/issues/${match.id}`,
    href: match === undefined && summary !== null ? siblingIssueUrl(summary.url, number) : null,
    reason,
  };
}

/**
 * The Relations group's rows. A blocker links to its Foundry page when the loaded list holds it, else to the
 * provider's issue page, which also serves one that is closed or untracked.
 */
export function relationRows(
  detail: IssueDetail,
  summary: IssueSummary | null,
  known: readonly Pick<IssueSummary, 'id' | 'issueNumber' | 'repositorySlug'>[],
): readonly SideRow[] {
  const blockers = detail.stateDetails?.blockedBy ?? [];
  const holder = summary?.conflictWaitsFor ?? null;
  return present([
    blockers.length > 0
      ? {
          type: 'issues',
          key: 'Blocked by',
          issues: blockers.map((b) => issueLink(b.issueNumber, b.reason ? `Triage: ${b.reason}` : null, summary, known)),
        }
      : null,
    holder === null
      ? null
      : { type: 'issues', key: 'Waits on a conflict fix for', issues: [issueLink(holder, null, summary, known)] },
  ]);
}

export interface SpendFigure {
  readonly value: string;
  readonly caption: string;
  /** Exact values shown on hover; null when the value is already exact. */
  readonly title: string | null;
  /** What screen readers read instead of `value`; null when `value` reads fine. */
  readonly srText: string | null;
}

export interface TimeSegment {
  readonly tone: Exclude<SpineTone, 'neutral'>;
  readonly label: string;
  readonly ms: number;
  readonly duration: string;
}

export interface SpendView {
  readonly figures: readonly SpendFigure[];
  /** Null when the log does not cover the issue's life, or no time was attributed. */
  readonly segments: readonly TimeSegment[] | null;
  readonly barLabel: string | null;
  /** "plus <duration> while Foundry was off"; null unless buckets exist and downtime was excluded. */
  readonly downtimeNote: string | null;
}

const SEGMENTS: readonly {
  readonly tone: TimeSegment['tone'];
  readonly label: string;
  readonly key: 'claudeWorking' | 'foundryCode' | 'waiting' | 'you';
}[] = [
  { tone: 'claude', label: 'Claude working', key: 'claudeWorking' },
  { tone: 'code', label: 'Foundry code', key: 'foundryCode' },
  { tone: 'waiting', label: 'Waiting', key: 'waiting' },
  { tone: 'you', label: 'Waiting on you', key: 'you' },
];

export function timeSegments(buckets: TimelineTimeBuckets): readonly TimeSegment[] {
  return SEGMENTS.filter((s) => buckets[s.key] > 0).map((s) => ({
    tone: s.tone,
    label: s.label,
    ms: buckets[s.key],
    duration: formatDuration(buckets[s.key]),
  }));
}

function bucketTotal(buckets: TimelineTimeBuckets): number {
  return buckets.claudeWorking + buckets.foundryCode + buckets.waiting + buckets.you;
}

function roundsWallMs(timeline: IssueTimeline, now: number): number | null {
  if (timeline.rounds.length === 0) {
    return null;
  }
  const newest = timeline.rounds[0];
  const oldest = timeline.rounds[timeline.rounds.length - 1];
  const end = newest.endedAt === null ? now : Date.parse(newest.endedAt);
  return Math.max(0, end - Date.parse(oldest.startedAt));
}

function runFigures(stats: RunStats | null): SpendFigure[] {
  if (stats === null || stats.runCount === 0) {
    return [];
  }
  const figures: SpendFigure[] = [
    { value: String(stats.runCount), caption: stats.runCount === 1 ? 'run' : 'runs', title: null, srText: null },
  ];
  if (stats.totalCostUsd !== null) {
    figures.push({ value: `$${stats.totalCostUsd.toFixed(2)}`, caption: 'cost', title: null, srText: null });
  }
  figures.push({
    value: `${formatCompactTokenTotal(stats.inputTokens)} / ${formatCompactTokenTotal(stats.outputTokens)}`,
    caption: 'tokens in / out',
    title: `${formatTokenTotal(stats.inputTokens)} in / ${formatTokenTotal(stats.outputTokens)} out`,
    srText: `${describeTokenTotal(stats.inputTokens, 'input tokens')}, ${describeTokenTotal(stats.outputTokens, 'output tokens')}`,
  });
  return figures;
}

/**
 * The Spend group: run count, cost and tokens from the summary's run stats, wall time from the Timeline, and the
 * "where the time went" bar from its Time Buckets. Null when nothing is known yet.
 */
export function spendView(
  summary: IssueSummary | null,
  timeline: IssueTimeline | null,
  now: number,
): SpendView | null {
  const figures = runFigures(summary?.runStats ?? null);
  const buckets = timeline?.timeBuckets ?? null;
  const wallMs = buckets !== null ? bucketTotal(buckets) : timeline === null ? null : roundsWallMs(timeline, now);
  if (wallMs !== null && wallMs > 0) {
    figures.push({ value: formatDuration(wallMs), caption: 'wall time', title: null, srText: null });
  }
  const segments = buckets === null ? [] : timeSegments(buckets);
  const barShown = segments.length > 0;
  if (figures.length === 0 && !barShown) {
    return null;
  }
  return {
    figures,
    segments: barShown ? segments : null,
    barLabel: barShown
      ? `Where the time went: ${segments.map((s) => `${s.label} ${s.duration}`).join(', ')}`
      : null,
    downtimeNote:
      buckets !== null && buckets.downtimeExcludedMs > 0
        ? `plus ${formatDuration(buckets.downtimeExcludedMs)} while Foundry was off`
        : null,
  };
}

