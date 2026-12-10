// Mirrors GET /api/retrospective/schedule (RetrospectiveScheduleResponse).

export type AuditResult = 'running' | 'completed' | 'failed';

/** Where an audit stands; it moves only forward, in this order. */
export type AuditStatus = 'requested' | 'claimed' | 'running' | 'completed' | 'failed';

export interface AuditCounts {
  readonly new: number;
  readonly resighted: number;
  readonly withdrawn: number;
  readonly reverts: number;
  readonly dropped: number;
}

/** What slowed an audit: a category token and a model-written note, rendered as text only. */
export interface AuditFriction {
  readonly category: string;
  readonly note: string;
}

/** The status an audit was in when it failed. */
export type AuditFailedDuring = 'requested' | 'claimed' | 'running';

/** The latest audit by start: the server's audit snapshot, also pushed as `AuditUpdated`. */
export interface LastAudit {
  readonly status: AuditStatus;
  /** Null until a Worker Slot is claimed for it. */
  readonly workerRunId: string | null;
  readonly startedAt: string;
  readonly claimedAt: string | null;
  readonly runStartedAt: string | null;
  readonly endedAt: string | null;
  readonly result: AuditResult;
  /** The provider host of its source repository; null when it reads the packet only. */
  readonly sourceHost: string | null;
  readonly sourceUnavailableReason: string | null;
  readonly failureCategory: string | null;
  /** Set once it completed. */
  readonly counts: AuditCounts | null;
  /** Model-written; null until completed. Render as text only. */
  readonly summary: string | null;
  /** Model-written; empty until completed. Render as text only. */
  readonly friction: readonly AuditFriction[];
  /** Null for an audit that did not fail, and for one that failed before this was kept. */
  readonly failedDuring: AuditFailedDuring | null;
  /** Null unless failed, and for one that failed before this was kept. Render as text only. */
  readonly failureReason: string | null;
}

export interface RetrospectiveSchedule {
  readonly lastAuditAt: string | null;
  readonly running: boolean;
  /** Null before the first audit, which is due once enough issues finish. */
  readonly nextDueAt: string | null;
  readonly issuesFinishedSince: number;
  readonly waitingForQuietQueue: boolean;
  /** Null before the first audit. */
  readonly lastAudit: LastAudit | null;
}

/** What run-now did: started, or refused with the server's problem detail. */
export type RunAuditOutcome = { readonly kind: 'started' } | { readonly kind: 'refused'; readonly detail: string };

export type AuditPhase = 'queued' | 'preparing' | 'running';

export const AUDIT_PHASES: readonly AuditPhase[] = ['queued', 'preparing', 'running'];

const STATUS_PHASE: Readonly<Record<'requested' | 'claimed' | 'running', AuditPhase>> = {
  requested: 'queued',
  claimed: 'preparing',
  running: 'running',
};

/** The phase an unended audit is in; null once it completed or failed. */
export function currentPhase(audit: LastAudit): AuditPhase | null {
  return audit.status === 'completed' || audit.status === 'failed' ? null : STATUS_PHASE[audit.status];
}

/** The phase a failed audit failed in; an audit that failed before it was kept falls back to the last phase with a timestamp. */
export function failedPhase(audit: LastAudit): AuditPhase | null {
  if (audit.status !== 'failed') {
    return null;
  }
  if (audit.failedDuring !== null) {
    return STATUS_PHASE[audit.failedDuring];
  }
  if (audit.runStartedAt !== null) {
    return 'running';
  }
  return audit.claimedAt !== null ? 'preparing' : 'queued';
}

export const FAILED_PHASE_WORD: Readonly<Record<AuditPhase, string>> = {
  queued: 'queued',
  preparing: 'preparing input',
  running: 'running',
};

const SOURCE_UNAVAILABLE_WORDS: Readonly<Record<string, string>> = {
  repository_unset: 'no source repository set',
  repository_removed: 'source repository removed',
  no_running_commit: 'no running commit',
  commit_not_on_remote: 'commit not on the remote',
};

export function sourceUnavailableText(reason: string): string {
  return SOURCE_UNAVAILABLE_WORDS[reason] ?? reason.replaceAll('_', ' ');
}

/** A friction item's category token in words. */
export function frictionCategoryText(category: string): string {
  return category.replaceAll('_', ' ');
}

/**
 * Every non-zero count in words, "1 new · 1 re-sighted · 4 withdrawn", "No changes" when all are zero.
 * The new, re-sighted and withdrawn parts carry the `change` filter that lists their suggestions.
 */
export interface CountPart {
  readonly text: string;
  readonly change: 'raised' | 'resighted' | 'withdrawn' | null;
}

export function countParts(counts: AuditCounts): readonly CountPart[] {
  const all: readonly (CountPart & { readonly n: number })[] = [
    { text: `${counts.new} new`, change: 'raised', n: counts.new },
    { text: `${counts.resighted} re-sighted`, change: 'resighted', n: counts.resighted },
    { text: `${counts.withdrawn} withdrawn`, change: 'withdrawn', n: counts.withdrawn },
    { text: `${counts.reverts} ${counts.reverts === 1 ? 'revert' : 'reverts'} proposed`, change: null, n: counts.reverts },
    { text: `${counts.dropped} dropped by path check`, change: null, n: counts.dropped },
  ];
  return all
    .filter((p) => p.n > 0)
    .map(({ text, change }): CountPart => ({ text, change }));
}
