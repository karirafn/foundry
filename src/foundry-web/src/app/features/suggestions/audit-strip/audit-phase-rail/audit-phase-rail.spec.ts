import { TestBed } from '@angular/core/testing';
import { LastAudit } from '../audit-schedule.model';
import { AuditPhaseRailComponent } from './audit-phase-rail';

const BASE: LastAudit = {
  status: 'running',
  workerRunId: 'run-1',
  startedAt: '2026-12-07T12:00:00Z',
  claimedAt: '2026-12-07T12:08:00Z',
  runStartedAt: '2026-12-07T12:09:00Z',
  endedAt: null,
  result: 'running',
  sourceHost: null,
  sourceUnavailableReason: null,
  failureCategory: null,
  counts: null,
  summary: null,
  friction: [],
  failedDuring: null,
  failureReason: null,
};

function render(audit: LastAudit, now: string) {
  TestBed.resetTestingModule();
  const fixture = TestBed.createComponent(AuditPhaseRailComponent);
  fixture.componentRef.setInput('audit', audit);
  fixture.componentRef.setInput('now', Date.parse(now));
  fixture.detectChanges();
  const steps = [...(fixture.nativeElement as HTMLElement).querySelectorAll('.phase-rail__step')];
  return steps.map((s) => ({
    status: s.getAttribute('data-status'),
    duration: s.querySelector('.phase-rail__duration')?.textContent?.trim() ?? null,
  }));
}

describe('AuditPhaseRailComponent', () => {
  it('shows each completed phase\'s duration and the current phase\'s live elapsed time', () => {
    expect(render(BASE, '2026-12-07T12:09:30Z')).toEqual([
      { status: 'done', duration: '8m' },
      { status: 'done', duration: '1m' },
      { status: 'current', duration: '30s' },
    ]);
  });

  it('shows no duration for a phase whose start is unknown', () => {
    const rail = render({ ...BASE, status: 'requested', claimedAt: null, runStartedAt: null }, '2026-12-07T12:03:00Z');

    expect(rail).toEqual([
      { status: 'current', duration: '3m' },
      { status: 'upcoming', duration: null },
      { status: 'upcoming', duration: null },
    ]);
  });

  it('ends the failed phase at the audit\'s end', () => {
    const rail = render(
      { ...BASE, status: 'failed', result: 'failed', failedDuring: 'running', endedAt: '2026-12-07T12:09:47Z' },
      '2026-12-07T13:00:00Z');

    expect(rail[2]).toEqual({ status: 'failed', duration: '47s' });
  });

  it('shows no duration for a completed phase whose next phase never recorded its start', () => {
    const rail = render(
      { ...BASE, status: 'failed', result: 'failed', failedDuring: 'running', runStartedAt: null, endedAt: '2026-12-07T12:09:47Z' },
      '2026-12-07T13:00:00Z');

    expect(rail[1]).toEqual({ status: 'done', duration: null });
  });
});
