import {
  AuditCounts,
  LastAudit,
  countParts,
  currentPhase,
  failedPhase,
  sourceUnavailableText,
} from './audit-schedule.model';

const ZERO: AuditCounts = { new: 0, resighted: 0, withdrawn: 0, reverts: 0, dropped: 0 };

function audit(overrides: Partial<LastAudit> = {}): LastAudit {
  return {
    status: 'completed',
    workerRunId: 'run-1',
    startedAt: '2026-12-01T08:00:00Z',
    claimedAt: '2026-12-01T08:08:00Z',
    runStartedAt: '2026-12-01T08:09:00Z',
    sourceHost: null,
    sourceUnavailableReason: null,
    endedAt: '2026-12-01T08:30:00Z',
    result: 'completed',
    failureCategory: null,
    counts: ZERO,
    summary: null,
    friction: [],
    failedDuring: null,
    failureReason: null,
    ...overrides,
  };
}

describe('countParts', () => {
  it('lists every non-zero count in order, with links on new, re-sighted and withdrawn only', () => {
    const parts = countParts({ new: 1, resighted: 1, withdrawn: 4, reverts: 1, dropped: 1 });

    expect(parts).toEqual([
      { text: '1 new', change: 'raised' },
      { text: '1 re-sighted', change: 'resighted' },
      { text: '4 withdrawn', change: 'withdrawn' },
      { text: '1 revert proposed', change: null },
      { text: '1 dropped by path check', change: null },
    ]);
  });

  it('leaves out zero counts and pluralises reverts', () => {
    expect(countParts({ ...ZERO, reverts: 2 }).map((p) => p.text)).toEqual(['2 reverts proposed']);
  });

  it('is empty when every count is zero', () => {
    expect(countParts(ZERO)).toEqual([]);
  });
});

describe('currentPhase', () => {
  it.each([
    ['requested', 'queued'],
    ['claimed', 'preparing'],
    ['running', 'running'],
    ['completed', null],
    ['failed', null],
  ] as const)('maps %s to %s', (status, phase) => {
    expect(currentPhase(audit({ status }))).toBe(phase);
  });
});

describe('failedPhase', () => {
  it('is null for an audit that did not fail', () => {
    expect(failedPhase(audit())).toBeNull();
  });

  it.each([
    ['requested', 'queued'],
    ['claimed', 'preparing'],
    ['running', 'running'],
  ] as const)('maps failedDuring %s to %s', (failedDuring, phase) => {
    expect(failedPhase(audit({ status: 'failed', failedDuring }))).toBe(phase);
  });

  it('falls back to the last phase with a timestamp when failedDuring is null', () => {
    expect(failedPhase(audit({ status: 'failed' }))).toBe('running');
    expect(failedPhase(audit({ status: 'failed', runStartedAt: null }))).toBe('preparing');
    expect(failedPhase(audit({ status: 'failed', runStartedAt: null, claimedAt: null }))).toBe('queued');
  });
});

describe('sourceUnavailableText', () => {
  it.each([
    ['repository_unset', 'no source repository set'],
    ['repository_removed', 'source repository removed'],
    ['no_running_commit', 'no running commit'],
    ['commit_not_on_remote', 'commit not on the remote'],
    ['some_new_reason', 'some new reason'],
  ])('words %s', (token, words) => {
    expect(sourceUnavailableText(token)).toBe(words);
  });
});
