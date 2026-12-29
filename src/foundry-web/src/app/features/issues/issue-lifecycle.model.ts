import { IssueState } from './issue.model';

const LIFECYCLE: Record<IssueState, 'active' | 'resolved'> = {
  detected: 'active',
  queued: 'active',
  blocked: 'active',
  triage_blocked: 'active',
  revision_blocked: 'active',
  continuation_blocked: 'active',
  in_progress: 'active',
  review: 'active',
  rebase_pending: 'active',
  checks_pending: 'active',
  merge_pending: 'active',
  mark_ready_pending: 'active',
  awaiting_input: 'active',
  unchanged: 'active',
  failed: 'active',
  continuable_failed: 'active',
  continuation_queued: 'active',
  revision_queued: 'active',
  revision_in_progress: 'active',
  revision_failed: 'active',
  triage_queued: 'active',
  triage_in_progress: 'active',
  triage_failed: 'active',
  publish_failed: 'active',
  publish_blocked: 'active',
  branch_diverged: 'active',
  review_queued: 'active',
  review_in_progress: 'active',
  review_failed: 'active',
  completed: 'resolved',
};

const statesOf = (kind: 'active' | 'resolved'): ReadonlySet<IssueState> =>
  new Set((Object.keys(LIFECYCLE) as IssueState[]).filter((state) => LIFECYCLE[state] === kind));

export const ACTIVE_STATES: ReadonlySet<IssueState> = statesOf('active');

export const RESOLVED_STATES: ReadonlySet<IssueState> = statesOf('resolved');

export function isResolvedState(state: IssueState): boolean {
  return RESOLVED_STATES.has(state);
}

const KNOWN_STATES: ReadonlySet<IssueState> = new Set<IssueState>([
  ...ACTIVE_STATES,
  ...RESOLVED_STATES,
]);

export function isKnownState(state: string): state is IssueState {
  return (KNOWN_STATES as ReadonlySet<string>).has(state);
}
