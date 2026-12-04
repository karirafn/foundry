import { IssueSummary, PostmortemSkippedReason } from '../../issues/issue.model';
import { getFailureCategoryDisplay } from '../../../shared/utils/failure-category';

/** Where the issue's Post-mortem step stands, as the served lifecycle declares it. */
export type PostmortemState =
  | { readonly kind: 'none' }
  | { readonly kind: 'skipped'; readonly reason: PostmortemSkippedReason | null }
  | { readonly kind: 'queued'; readonly since: string }
  | { readonly kind: 'running' }
  | { readonly kind: 'failed'; readonly category: string | null }
  | { readonly kind: 'done' };

const NONE: PostmortemState = { kind: 'none' };

/** Reads the Post-mortem step and its queue wait off the served lifecycle; the client composes nothing. */
export function postmortemState(summary: IssueSummary | null): PostmortemState {
  const lifecycle = summary?.lifecycle ?? [];
  const queued = lifecycle.find((s) => s.step === 'postmortem_queued');
  const run = lifecycle.find((s) => s.step === 'postmortem');
  if (summary === null || run === undefined) {
    return NONE;
  }
  if (run.status === 'skipped') {
    return { kind: 'skipped', reason: summary.postmortemSkippedReason ?? null };
  }
  if (queued?.status === 'current') {
    return { kind: 'queued', since: summary.enteredStateAt };
  }
  if (run.status === 'current') {
    return run.phase === 'failed'
      ? { kind: 'failed', category: summary.postmortemFailureCategory ?? null }
      : { kind: 'running' };
  }
  return run.status === 'done' ? { kind: 'done' } : NONE;
}

const SKIPPED_LINES: Readonly<Record<PostmortemSkippedReason, string>> = {
  no_friction: 'No post-mortem: the runs had no friction to judge.',
  switched_off: 'No post-mortem: Self-improvement was off.',
  untracked: 'No post-mortem: finished before post-mortems were recorded.',
  issue_removed: 'No post-mortem: the issue stopped being tracked.',
};

/**
 * The one line the section shows for a state that has neither live activity nor a diagnosis; null for the states
 * that show those instead. `elapsed` is the time the post-mortem has waited, and `selfImprovementEnabled` is null
 * until the settings load.
 */
export function postmortemLine(
  state: PostmortemState,
  elapsed: string | null,
  selfImprovementEnabled: boolean | null,
): string | null {
  switch (state.kind) {
    case 'skipped':
      return state.reason === null ? 'No post-mortem.' : SKIPPED_LINES[state.reason];
    case 'queued':
      if (selfImprovementEnabled === false) {
        return 'Waiting: Self-improvement is off';
      }
      return elapsed === null ? 'Waiting for a free slot' : `Waiting for a free slot · ${elapsed}`;
    case 'failed':
      return `Post-mortem failed: ${failureLabel(state.category)}`;
    default:
      return null;
  }
}

// An unknown category still names what the server sent rather than hiding it.
function failureLabel(category: string | null): string {
  if (category === null) {
    return 'unknown';
  }
  return getFailureCategoryDisplay(category)?.label ?? category;
}
