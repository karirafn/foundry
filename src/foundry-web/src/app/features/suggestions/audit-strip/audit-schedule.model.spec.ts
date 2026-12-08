import { AuditCounts, LastAudit, auditResultText } from './audit-schedule.model';

function completed(counts: Partial<AuditCounts>): LastAudit {
  return {
    status: 'completed',
    workerRunId: 'run-1',
    startedAt: '2026-12-01T08:00:00Z',
    claimedAt: null,
    runStartedAt: null,
    sourceHost: null,
    sourceUnavailableReason: null,
    endedAt: '2026-12-01T08:30:00Z',
    result: 'completed',
    failureCategory: null,
    counts: { new: 0, resighted: 0, withdrawn: 0, reverts: 0, dropped: 0, ...counts },
  };
}

describe('auditResultText', () => {
  it('lists new, re-sighted and proposed reverts', () => {
    expect(auditResultText(completed({ new: 4, resighted: 2, reverts: 1 }))).toBe(
      '4 new, 2 re-sighted, 1 revert proposed');
  });

  it('leaves out the parts that are zero and pluralises reverts', () => {
    expect(auditResultText(completed({ new: 0, resighted: 3, reverts: 2 }))).toBe('3 re-sighted, 2 reverts proposed');
  });

  it('says No changes when nothing was raised, re-sighted or reverted', () => {
    expect(auditResultText(completed({ withdrawn: 5, dropped: 2 }))).toBe('No changes');
  });

  it('names the failure category of a failed audit', () => {
    const failed: LastAudit = { ...completed({}), result: 'failed', failureCategory: 'timeout', counts: null };
    expect(auditResultText(failed)).toBe('Failed (timeout)');
  });

  it('says Running while the audit runs', () => {
    const running: LastAudit = { ...completed({}), result: 'running', endedAt: null, counts: null };
    expect(auditResultText(running)).toBe('Running');
  });
});
