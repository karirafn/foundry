import { formatMergeSkippedReason } from './merge-outcome.format';

describe('formatMergeSkippedReason', () => {
  it.each([
    ['not_mergeable', 'not mergeable'],
    ['unauthorized', 'no merge permission'],
    ['head_moved', 'branch moved after checks'],
    ['provider_error', 'provider error'],
    ['fell_behind', 'fell behind'],
    ['catch_up_failed', 'catch-up failed'],
    ['ci_files', 'changes CI files'],
    ['agent_files', 'changes agent instructions'],
    ['person_merged_paths', 'changes paths you merge'],
  ])('labels %s as %s', (reason, label) => {
    expect(formatMergeSkippedReason(reason)).toBe(label);
  });

  it('falls back to the raw token for an unknown reason', () => {
    expect(formatMergeSkippedReason('from_the_future')).toBe('from_the_future');
  });

  it.each([null, undefined, ''])('is null for %o', (reason) => {
    expect(formatMergeSkippedReason(reason)).toBeNull();
  });
});
