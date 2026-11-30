import { formatRebaseSkippedReason, rebaseOutcomeBadge, rebaseOutcomeLabel } from './rebase-outcome.format';

describe('formatRebaseSkippedReason', () => {
  it.each([
    ['provider-error', 'provider error'],
    ['permission-denied', 'permission denied'],
    ['force-push-protected', 'force-push protected'],
    ['not-found', 'not found'],
    ['already-upstream', 'already upstream'],
    ['stale-head', 'stale head'],
    ['fell-behind', 'fell behind again'],
  ])('labels %s as %s', (reason, label) => {
    expect(formatRebaseSkippedReason(reason)).toBe(label);
  });

  it('falls back to the raw text for an unknown reason', () => {
    expect(formatRebaseSkippedReason('from-the-future')).toBe('from-the-future');
  });

  it.each([null, undefined, ''])('is null for %o', (reason) => {
    expect(formatRebaseSkippedReason(reason)).toBeNull();
  });
});

describe('rebaseOutcomeLabel', () => {
  it.each([
    ['up_to_date', 'Up to date'],
    ['rebased', 'Rebased'],
    ['disabled', 'Disabled'],
    ['conflict', 'Conflict'],
  ])('labels %s as %s', (outcome, label) => {
    expect(rebaseOutcomeLabel(outcome)).toBe(label);
  });

  it('labels a skipped rebase with its reason', () => {
    expect(rebaseOutcomeLabel('skipped', 'already-upstream')).toBe('Skipped (already upstream)');
  });

  it('labels a skipped rebase without a reason', () => {
    expect(rebaseOutcomeLabel('skipped', null)).toBe('Skipped');
  });

  it.each([null, undefined, ''])('is null for %o', (outcome) => {
    expect(rebaseOutcomeLabel(outcome)).toBeNull();
  });
});

describe('rebaseOutcomeBadge', () => {
  it('shows a conflict as an error', () => {
    expect(rebaseOutcomeBadge('conflict', null)).toEqual({
      label: 'Rebase conflict',
      cssClass: 'issue-card__checks-badge--error',
    });
  });

  it('shows a skipped rebase with its short reason as a warning', () => {
    expect(rebaseOutcomeBadge('skipped', 'stale-head')).toEqual({
      label: 'Rebase skipped: stale head',
      cssClass: 'issue-card__checks-badge--warning',
    });
  });

  it('shows a skipped rebase without a reason', () => {
    expect(rebaseOutcomeBadge('skipped', null)?.label).toBe('Rebase skipped');
  });

  it.each(['up_to_date', 'rebased', 'disabled', null, undefined])('shows nothing for %o', (outcome) => {
    expect(rebaseOutcomeBadge(outcome, null)).toBeNull();
  });
});
