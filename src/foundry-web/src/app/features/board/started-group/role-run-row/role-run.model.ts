import { AgentActivity } from '../../../../core/models/agent-activity.model';

/** A live post-mortem run on the board; its issue is finished, so it is kept apart from the issue rows. */
export interface RoleRunItem {
  readonly workerRunId: string;
  readonly role: 'postmortem';
  /** The issue the post-mortem explains. */
  readonly issueId: string | null;
}

export function toRoleRunItem(activity: AgentActivity): RoleRunItem | null {
  if (activity.role !== 'postmortem') {
    return null;
  }
  return { workerRunId: activity.workerRunId, role: 'postmortem', issueId: activity.issueId };
}

/** One row per live post-mortem Agent Activity. */
export function roleRunItems(activities: readonly AgentActivity[]): RoleRunItem[] {
  return activities.flatMap((activity) => {
    const item = toRoleRunItem(activity);
    return item === null ? [] : [item];
  });
}

/** The row's visible label: "Post-mortem #123" ("#…" until the number loads). */
export function roleRunLabel(issueNumber: number | null): string {
  return `Post-mortem #${issueNumber ?? '…'}`;
}

/** The row button's accessible name: the label and where it leads. */
export function roleRunAccessibleName(issueNumber: number | null): string {
  return `${roleRunLabel(issueNumber)}, open issue`;
}
