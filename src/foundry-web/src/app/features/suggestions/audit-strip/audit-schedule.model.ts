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

/**
 * The audit's outcome in words: "4 new, 2 re-sighted, 1 revert proposed", leaving out parts that are zero, "No
 * changes" when all three are zero, or "Failed (category)".
 */
export function auditResultText(audit: LastAudit): string {
  if (audit.result === 'running') {
    return 'Running';
  }
  if (audit.result === 'failed') {
    return `Failed (${audit.failureCategory ?? 'unknown'})`;
  }
  const counts = audit.counts;
  if (counts === null) {
    return 'Completed';
  }
  const parts = [
    counts.new > 0 ? `${counts.new} new` : null,
    counts.resighted > 0 ? `${counts.resighted} re-sighted` : null,
    counts.reverts > 0 ? `${counts.reverts} ${counts.reverts === 1 ? 'revert' : 'reverts'} proposed` : null,
  ].filter((p) => p !== null);
  return parts.length === 0 ? 'No changes' : parts.join(', ');
}
