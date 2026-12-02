import { AgentActivity } from '../../../../core/models/agent-activity.model';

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
}

export function toRoleRunItem(activity: AgentActivity): RoleRunItem | null {
  if (activity.role !== 'postmortem' && activity.role !== 'retrospective') {
    return null;
  }
  return { workerRunId: activity.workerRunId, role: activity.role, issueId: activity.issueId };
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
