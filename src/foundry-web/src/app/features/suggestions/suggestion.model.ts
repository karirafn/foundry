// Hand-written until the generated schema carries the suggestion endpoints.

export type SuggestionState =
  | 'vetting'
  | 'open'
  | 'dismissed'
  | 'issue_created'
  | 'merged'
  | 'measured'
  | 'closed_unmerged'
  | 'withdrawn'
  | 'stale';

export type SuggestionType = 'feature' | 'bug' | 'refactor' | 'documentation';
export type SuggestionEffort = 'S' | 'M' | 'L';
export type SuggestionConfidence = 'low' | 'medium' | 'high';
export type ImprovementRole = 'postmortem' | 'retrospective';
/** The role of a run whose transcript a suggestion links: the role that raised or sighted it, or its vetting. */
export type TranscriptRole = ImprovementRole | 'vetting';
export type MeasurementOutcome = 'helped' | 'no_improvement' | 'insufficient_data';

/** Where a suggestion came from: its earliest sighting. */
export interface SuggestionOrigin {
  role: ImprovementRole;
  at: string;
  workerRunId: string | null;
  /** Set only for a post-mortem whose issue still exists. */
  issueNumber: number | null;
}

/** The change an audit made to a suggestion, as the run filter names it. */
export type SuggestionChange = 'raised' | 'resighted' | 'withdrawn';

/**
 * One stored text of a suggestion. `vetterReason` and `vettingRunId` say why and by which vetting run the
 * previous version was reworked into this one; both are null on round 0.
 */
export interface SuggestionVersionItem {
  round: number;
  title: string;
  summary: string;
  vetterReason: string | null;
  vettingRunId: string | null;
  createdAt: string;
}

/** One row of the ranked list. Every text field is model-written: render it as text only. */
export interface SuggestionListItem {
  id: string;
  title: string;
  /** Model-written; the row clamps it to two lines. */
  summary: string;
  origin: SuggestionOrigin;
  state: SuggestionState;
  /** The reason of the latest change into the current state. */
  stateReason: string;
  /** The role run whose verdict made that change; null for a person's change. */
  stateWorkerRunId: string | null;
  stateChangedAt: string;
  /** Null when the suggestion targets Foundry itself. */
  targetRepositoryId: string | null;
  /** 'Foundry' or the repository slug. */
  targetName: string;
  type: SuggestionType;
  /** 1–5. */
  benefit: number;
  effort: SuggestionEffort;
  confidence: SuggestionConfidence;
  /** Counted sightings. */
  sightings: number;
  reRaised: boolean;
  createdAt: string;
  /** Set only while a vetting suggestion has spent its attempt budget and waits for a retry. */
  vettingFailure: string | null;
  /** Every stored text in round order; the last is the current one. */
  versions: SuggestionVersionItem[];
}

export interface SuggestionPage {
  items: SuggestionListItem[];
  nextCursor: string | null;
  /** The number of suggestions matching the filter before paging. */
  total: number;
}

export interface CitedMetric {
  label: string;
  definition: string;
  value: number | null;
  denominator: number | null;
}

export interface SuggestionSighting {
  recordedAt: string;
  role: ImprovementRole;
  workerRunId: string | null;
  counted: boolean;
}

export interface MeasurementEntry {
  label: string;
  definition: string;
  decides: boolean;
  beforeValue: number | null;
  beforeDenominator: number | null;
  afterValue: number | null;
  afterDenominator: number | null;
}

export interface SuggestionMeasurement {
  outcome: MeasurementOutcome;
  afterWindowStart: string | null;
  afterWindowEnd: string | null;
  entries: MeasurementEntry[];
}

export interface SuggestionDetail extends SuggestionListItem {
  change: string;
  acceptanceCriteria: string[];
  files: string[];
  revertOf: string | null;
  citedMetrics: CitedMetric[];
  sightingHistory: SuggestionSighting[];
  measurement: SuggestionMeasurement | null;
  filedIssueUrl: string | null;
}

/** The issue Foundry would file, as the operator edits it before confirming. */
export interface IssueDraft {
  title: string;
  body: string;
}

export type IssueFilingStatus = 'requested' | 'filed' | 'filed_without_trigger_label' | 'failed';

export interface IssueFiling {
  status: IssueFilingStatus;
  issueNumber: number | null;
  issueUrl: string | null;
  message: string | null;
  reason: string | null;
}

/** The state filter: one state, every state (`all`), or withdrawn and stale together. */
export type SuggestionStateFilter =
  'all' | 'withdrawn_stale' | Exclude<SuggestionState, 'withdrawn' | 'stale'>;

/** The target filter: every target (`all`), Foundry itself, or a repository id. */
export type SuggestionTargetFilter = string;

export const ALL_TARGETS = 'all';
export const FOUNDRY_TARGET = 'foundry';

export const ISSUE_TITLE_MAX = 256;
export const ISSUE_BODY_MAX = 20000;
export const DISMISS_REASON_MAX = 300;

export const STATE_LABELS: Readonly<Record<SuggestionState, string>> = {
  vetting: 'Vetting',
  open: 'Open',
  dismissed: 'Dismissed',
  issue_created: 'Issue created',
  merged: 'Merged',
  measured: 'Measured',
  closed_unmerged: 'Closed unmerged',
  withdrawn: 'Withdrawn',
  stale: 'Stale',
};

export const STATE_FILTERS: readonly {
  readonly value: SuggestionStateFilter;
  readonly label: string;
}[] = [
  { value: 'all', label: 'All' },
  { value: 'open', label: 'Open' },
  { value: 'vetting', label: 'Vetting' },
  { value: 'issue_created', label: 'Issue created' },
  { value: 'merged', label: 'Merged' },
  { value: 'measured', label: 'Measured' },
  { value: 'dismissed', label: 'Dismissed' },
  { value: 'closed_unmerged', label: 'Closed unmerged' },
  { value: 'withdrawn_stale', label: 'Withdrawn / Stale' },
];

export const TYPE_LABELS: Readonly<Record<SuggestionType, string>> = {
  feature: 'Feature',
  bug: 'Bug',
  refactor: 'Refactor',
  documentation: 'Documentation',
};

export const CONFIDENCE_LABELS: Readonly<Record<SuggestionConfidence, string>> = {
  low: 'Low',
  medium: 'Medium',
  high: 'High',
};

export const ROLE_LABELS: Readonly<Record<ImprovementRole, string>> = {
  postmortem: 'Postmortem',
  retrospective: 'Retrospective',
};

export const OUTCOME_LABELS: Readonly<Record<MeasurementOutcome, string>> = {
  helped: 'Helped',
  no_improvement: 'No improvement',
  insufficient_data: 'Insufficient data',
};

/** A state's label; a state this dashboard does not know shows as its raw token. */
export function stateLabel(state: string): string {
  return Object.hasOwn(STATE_LABELS, state) ? STATE_LABELS[state as SuggestionState] : state;
}

/** How many times the vetter reworked a suggestion: its highest version round. */
export function reworkCount(item: SuggestionListItem): number {
  return item.versions.reduce((highest, version) => Math.max(highest, version.round), 0);
}

/** The `state` query values a state filter sends; empty for every state. */
export function stateParams(filter: SuggestionStateFilter): SuggestionState[] {
  if (filter === 'all') {
    return [];
  }
  return filter === 'withdrawn_stale' ? ['withdrawn', 'stale'] : [filter];
}

/** Whether an item belongs in the list under the given filters. */
export function matchesFilters(
  item: SuggestionListItem,
  state: SuggestionStateFilter,
  target: SuggestionTargetFilter,
): boolean {
  const states = stateParams(state);
  if (states.length > 0 && !states.includes(item.state)) {
    return false;
  }
  if (target === ALL_TARGETS) {
    return true;
  }
  return target === FOUNDRY_TARGET
    ? item.targetRepositoryId === null
    : item.targetRepositoryId === target;
}

/** The repository slug's last segment; a name without a '/' (such as 'Foundry') is returned whole. */
export function shortTarget(targetName: string): string {
  return targetName.slice(targetName.lastIndexOf('/') + 1);
}

/** A snapshot figure: "value / denominator", the value alone, or "—" when none was recorded. */
export function formatFigure(value: number | null, denominator: number | null): string {
  if (value === null) {
    return '—';
  }
  return denominator === null ? `${value}` : `${value} / ${denominator}`;
}

const EFFORT_ORDER: Readonly<Record<SuggestionEffort, number>> = { S: 0, M: 1, L: 2 };

/**
 * Why `first` ranks above `second`: the first key, in the server's order, on which they differ.
 * Mirrors SuggestionRanking.cs (Improvement module): benefit descending, counted sightings
 * descending, effort S < M < L, then created ascending. Null when there is no `second`, or when
 * a stale order has `first` losing on the deciding key.
 */
export function leadReason(
  first: SuggestionListItem,
  second: SuggestionListItem | null,
): string | null {
  if (second === null) {
    return null;
  }
  if (first.benefit !== second.benefit) {
    return first.benefit > second.benefit ? `Highest benefit (${first.benefit}/5)` : null;
  }
  if (first.sightings !== second.sightings) {
    if (first.sightings < second.sightings) {
      return null;
    }
    const runs = first.sightings === 1 ? 'run' : 'runs';
    return `Seen most often (${first.sightings} ${runs})`;
  }
  if (first.effort !== second.effort) {
    return EFFORT_ORDER[first.effort] < EFFORT_ORDER[second.effort]
      ? `Smallest effort (${first.effort})`
      : null;
  }
  if (first.createdAt !== second.createdAt && first.createdAt > second.createdAt) {
    return null;
  }
  return 'Raised first';
}
