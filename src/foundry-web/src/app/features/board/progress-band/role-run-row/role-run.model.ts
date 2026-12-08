import { AgentActivity } from '../../../../core/models/agent-activity.model';
import { AuditProgressItem } from '../../board.model';

export type RoleRunRole = 'postmortem' | 'retrospective';

/**
 * A live run of an improvement role on the board. Kept apart from the issue lifecycle items: an audit has no
 * issue, and a post-mortem's issue is finished, not in progress.
 */
export interface RoleRunItem {
  readonly workerRunId: string;
  readonly role: RoleRunRole;
  /** The issue a post-mortem explains; null for an audit. */
  readonly issueId: string | null;
  /**
   * When the run claimed its Worker Slot, from the audit's snapshot; null when only its Agent Activity
   * is known, whose `createdAt` is then the claim.
   */
  readonly claimedAt: string | null;
}

export function toRoleRunItem(activity: AgentActivity): RoleRunItem | null {
  if (activity.role !== 'postmortem' && activity.role !== 'retrospective') {
    return null;
  }
  return {
    workerRunId: activity.workerRunId,
    role: activity.role,
    issueId: activity.issueId,
    claimedAt: null,
  };
}

/** The audit row the snapshot places in In progress, before or after its Agent Activity arrives. */
export function auditRunItem(audit: AuditProgressItem): RoleRunItem {
  return { workerRunId: audit.workerRunId, role: 'retrospective', issueId: null, claimedAt: audit.claimedAt };
}

/**
 * The band's improvement-run rows: one per live post-mortem or audit Agent Activity, except that an
 * audit the snapshot places in In progress has one row from the snapshot, which its Agent Activity
 * then fills, so the hand-over never lists it twice or drops it.
 */
export function roleRunItems(
  activities: readonly AgentActivity[],
  audit: AuditProgressItem | null,
): RoleRunItem[] {
  const live = activities.flatMap((activity) => {
    const item = toRoleRunItem(activity);
    return item === null || (audit !== null && item.workerRunId === audit.workerRunId) ? [] : [item];
  });
  return audit === null ? live : [...live, auditRunItem(audit)];
}

/** The row's visible label: "Post-mortem #123" ("#…" until the number loads), or "Audit". */
export function roleRunLabel(item: RoleRunItem, issueNumber: number | null): string {
  if (item.role === 'retrospective') {
    return 'Audit';
  }
  return `Post-mortem #${issueNumber ?? '…'}`;
}

/** The row button's accessible name: the label and where it leads. */
export function roleRunAccessibleName(item: RoleRunItem, issueNumber: number | null): string {
  return item.role === 'retrospective'
    ? `${roleRunLabel(item, issueNumber)}, open Suggestions`
    : `${roleRunLabel(item, issueNumber)}, open issue`;
}
