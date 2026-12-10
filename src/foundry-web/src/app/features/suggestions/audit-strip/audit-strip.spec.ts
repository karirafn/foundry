import { TestBed } from '@angular/core/testing';
import { WritableSignal, signal } from '@angular/core';
import { provideRouter } from '@angular/router';
import { Observable, Subject, of } from 'rxjs';
import { AgentActivity } from '../../../core/models/agent-activity.model';
import { AuditStatusService } from '../../../core/services/audit-status.service';
import { DispatchService } from '../../../core/services/dispatch.service';
import { ConnectionStatus } from '../../../core/services/hub-connection';
import { SettingsService } from '../../../core/services/settings.service';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { WorkerRunService } from '../../workers/worker-run.service';
import { LastAudit, RetrospectiveSchedule, RunAuditOutcome } from './audit-schedule.model';
import { AuditScheduleService } from './audit-schedule.service';
import { AuditStripComponent } from './audit-strip';

const LAST: LastAudit = {
  status: 'completed',
  workerRunId: 'run-audit-1',
  startedAt: '2026-11-30T08:00:00Z',
  claimedAt: '2026-11-30T08:08:00Z',
  runStartedAt: '2026-11-30T08:09:00Z',
  sourceHost: null,
  sourceUnavailableReason: null,
  endedAt: '2026-11-30T08:10:00Z',
  result: 'completed',
  failureCategory: null,
  counts: { new: 1, resighted: 1, withdrawn: 4, reverts: 1, dropped: 1 },
  summary: 'Read <b>the</b> packet.',
  friction: [{ category: 'missing_tool', note: 'No <i>grep</i>' }],
  failedDuring: null,
  failureReason: null,
};

function schedule(lastAudit: LastAudit | null, overrides: Partial<RetrospectiveSchedule> = {}): RetrospectiveSchedule {
  return {
    lastAuditAt: lastAudit?.startedAt ?? null,
    running: false,
    nextDueAt: '2026-12-07T08:00:00Z',
    issuesFinishedSince: 12,
    waitingForQuietQueue: false,
    lastAudit,
    ...overrides,
  };
}

function activity(): AgentActivity {
  return {
    workerRunId: 'run-audit-1',
    issueId: null,
    role: 'retrospective',
    createdAt: '2026-01-01T00:00:00Z',
    lastEventAt: null,
    tasks: [],
    currentTask: null,
    completedTaskCount: 0,
    subagents: [],
    inFlightTool: null,
    tokens: { inputTokens: 0, outputTokens: null },
    backgroundTasks: [],
  };
}

interface Options {
  readonly last?: LastAudit | null;
  readonly schedule?: RetrospectiveSchedule | null;
  readonly switchOn?: boolean | null;
  readonly runNow?: Observable<RunAuditOutcome>;
}

function setup(options: Options = {}) {
  const last = options.last === undefined ? LAST : options.last;
  const scheduleSignal: WritableSignal<RetrospectiveSchedule | null> = signal(
    options.schedule === undefined ? schedule(last) : options.schedule);
  const lastAudit: WritableSignal<LastAudit | null> = signal(last);
  const runNow = vi.fn(() => options.runNow ?? of<RunAuditOutcome>({ kind: 'started' }));
  const switchOn = options.switchOn === undefined ? true : options.switchOn;
  const settings = signal(switchOn === null ? null : { selfImprovementEnabled: switchOn });
  const loadSettings = vi.fn(() => Promise.resolve('loaded'));
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    imports: [AuditStripComponent],
    providers: [
      provideRouter([]),
      { provide: AuditScheduleService, useValue: { runNow } },
      { provide: AuditStatusService, useValue: { schedule: scheduleSignal, lastAudit } },
      { provide: SettingsService, useValue: { settings, loadSettings } },
      {
        provide: DispatchService,
        useValue: {
          isDispatchPaused: signal(false),
          usageLimitResetsAt: signal(null),
          pausedHosts: signal([]),
        },
      },
      { provide: WorkerRunService, useValue: { getLog: () => of('line') } },
      {
        provide: WorkerSignalRService,
        useValue: {
          roleRuns: signal([activity()]),
          agentActivityForRun: () => null,
          agentActivityForIssue: () => null,
          connectionStatus: signal<ConnectionStatus>('connected'),
          streamLog: () => new Subject<string>(),
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(AuditStripComponent);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const runButton = () => el.querySelector<HTMLButtonElement>('.audit-strip__run')!;
  const set = (audit: LastAudit) => {
    lastAudit.set(audit);
    fixture.detectChanges();
  };
  return { fixture, el, runButton, runNow, set, loadSettings };
}

function text(node: Element | null | undefined): string {
  return (node?.textContent ?? '').replace(/\s+/g, ' ').trim();
}

function ofStatus(overrides: Partial<LastAudit>): LastAudit {
  return {
    ...LAST,
    endedAt: null,
    result: 'running',
    counts: null,
    summary: null,
    friction: [],
    ...overrides,
  };
}

const REQUESTED = ofStatus({ status: 'requested', claimedAt: null, runStartedAt: null, workerRunId: null });
const CLAIMED = ofStatus({ status: 'claimed', runStartedAt: null });
const RUNNING = ofStatus({ status: 'running' });

function nodeStatuses(el: HTMLElement): (string | null)[] {
  return [...el.querySelectorAll('.phase-rail__step')].map((n) => n.getAttribute('data-status'));
}

describe('AuditStripComponent', () => {
  it('is a region labelled Audit status, with Run audit now in the header row', () => {
    const { el, runButton } = setup();

    const section = el.querySelector('section')!;
    expect(text(el.querySelector(`#${section.getAttribute('aria-labelledby')}`))).toBe('Audit status');
    expect(runButton().closest('.audit-strip__header')).not.toBeNull();
  });

  describe('phases', () => {
    it('shows the Queued node current with the wait reason, start time and host while requested', () => {
      const { el } = setup({ last: { ...REQUESTED, sourceHost: 'github.com' } });

      expect(nodeStatuses(el)).toEqual(['current', 'upcoming', 'upcoming']);
      expect(text(el.querySelector('.audit-strip__detail'))).toContain('Waiting for a free slot');
      expect(text(el.querySelector('.audit-strip__meta'))).toContain('github.com');
      expect(el.querySelector('.audit-strip__meta time')?.getAttribute('datetime')).toBe(REQUESTED.startedAt);
    });

    it('shows Preparing source with Queued done and its duration while claimed', () => {
      const { el } = setup({ last: CLAIMED });

      expect(nodeStatuses(el)).toEqual(['done', 'current', 'upcoming']);
      expect(text(el.querySelector('.audit-strip__detail'))).toBe('Preparing source');
      expect(text(el.querySelector('.phase-rail__step'))).toContain('8m');
    });

    it('shows the live activity for the run while running', () => {
      const { el, runButton } = setup({ last: RUNNING });

      expect(nodeStatuses(el)).toEqual(['done', 'done', 'current']);
      expect(el.querySelector('fd-pane-activity')).not.toBeNull();
      expect(el.querySelector('.audit-strip__outcome')).toBeNull();
      expect(runButton().disabled).toBe(true);
    });

    it('marks the failedDuring node as failed and keeps the rail after a failure', () => {
      const { el } = setup({
        last: { ...CLAIMED, status: 'failed', result: 'failed', failedDuring: 'claimed', endedAt: '2026-11-30T08:09:30Z', failureCategory: 'timed_out' },
      });

      expect(nodeStatuses(el)).toEqual(['done', 'failed', 'upcoming']);
      expect(el.querySelector('.audit-strip__detail')).toBeNull();
    });

    it('marks Queued failed for a failure while requested', () => {
      const { el } = setup({
        last: { ...REQUESTED, status: 'failed', result: 'failed', failedDuring: 'requested', endedAt: '2026-11-30T08:01:00Z', failureCategory: 'timed_out' },
      });

      expect(nodeStatuses(el)).toEqual(['failed', 'upcoming', 'upcoming']);
    });

    it('shows no rail for a completed audit', () => {
      const { el } = setup();

      expect(el.querySelector('fd-audit-phase-rail')).toBeNull();
    });
  });

  describe('announcement', () => {
    it.each([
      [REQUESTED, 'Audit queued'],
      [CLAIMED, 'Audit preparing'],
      [RUNNING, 'Audit running'],
      [LAST, 'Audit finished'],
      [{ ...LAST, status: 'failed' as const, result: 'failed' as const }, 'Audit finished'],
    ])('announces %#', (audit, expected) => {
      const { el } = setup({ last: audit });

      expect(text(el.querySelector('[aria-live="polite"]'))).toBe(expected);
    });

    it('is empty before any audit', () => {
      const { el } = setup({ last: null });

      expect(text(el.querySelector('[aria-live="polite"]'))).toBe('');
    });

    it('changes with the status pushed', () => {
      const { el, set } = setup({ last: REQUESTED });

      set(CLAIMED);

      expect(text(el.querySelector('[aria-live="polite"]'))).toBe('Audit preparing');
    });
  });

  describe('outcome', () => {
    it('shows every non-zero count with separators, and the time, split, summary and friction', () => {
      const { el } = setup();

      expect(text(el.querySelector('.audit-strip__result'))).toBe(
        '1 new · 1 re-sighted · 4 withdrawn · 1 revert proposed · 1 dropped by path check');
      expect(text(el.querySelector('.audit-strip__last'))).toContain('Nov 30, 08:00');
      expect(text(el.querySelector('.audit-strip__split'))).toBe('queued 8m · ran 1m');
      expect(el.querySelector('.audit-strip__last time')?.getAttribute('datetime')).toBe(LAST.startedAt);
      expect(el.querySelector('.audit-strip__last time')?.getAttribute('title')).toMatch(/ago|day/);
      expect(text(el.querySelector('.audit-strip__summary'))).toBe('Read <b>the</b> packet.');
      expect(el.querySelector('.audit-strip__summary b')).toBeNull();
      expect(text(el.querySelector('.audit-strip__friction summary'))).toBe('Friction (1)');
      expect(text(el.querySelector('.audit-strip__friction li'))).toBe('missing tool: No <i>grep</i>');
      expect(el.querySelector<HTMLDetailsElement>('.audit-strip__friction')!.open).toBe(false);
    });

    it('links the new, re-sighted and withdrawn counts to the run filter, and leaves the rest as text', () => {
      const { el } = setup();

      const links = [...el.querySelectorAll('.audit-strip__result a')].map((a) => a.getAttribute('href'));
      expect(links).toEqual([
        '/suggestions?run=run-audit-1&change=raised',
        '/suggestions?run=run-audit-1&change=resighted',
        '/suggestions?run=run-audit-1&change=withdrawn',
      ]);
    });

    it('reads No changes when every count is zero, with no friction or summary', () => {
      const { el } = setup({
        last: { ...LAST, counts: { new: 0, resighted: 0, withdrawn: 0, reverts: 0, dropped: 0 }, summary: null, friction: [] },
      });

      expect(text(el.querySelector('.audit-strip__result'))).toBe('No changes');
      expect(el.querySelector('.audit-strip__summary')).toBeNull();
      expect(el.querySelector('.audit-strip__friction')).toBeNull();
    });

    it('says a packet-only audit read the packet only, with the reason in words', () => {
      const { el } = setup({ last: { ...LAST, sourceUnavailableReason: 'commit_not_on_remote' } });

      expect(text(el.querySelector('.audit-strip__packet-only'))).toBe(
        'Read the packet only (commit not on the remote)');
    });

    it('names the phase and category of a failed audit', () => {
      const { el } = setup({
        last: { ...LAST, status: 'failed', result: 'failed', failedDuring: 'claimed', counts: null, failureCategory: 'timed_out' },
      });

      expect(text(el.querySelector('.audit-strip__result'))).toMatch(/^Failed while preparing input \(TIMED OUT\)$/i);
    });

    it('shows a failed audit\'s reason as literal text on its own line under the failed line', () => {
      const { el } = setup({
        last: {
          ...LAST,
          status: 'failed',
          result: 'failed',
          failedDuring: 'claimed',
          counts: null,
          failureCategory: 'container_error',
          failureReason: '<b>x</b>',
        },
      });

      const failed = el.querySelector('.audit-strip__result--failed');
      const reason = el.querySelector('.audit-strip__failure-reason');
      expect(reason?.textContent).toBe('<b>x</b>');
      expect(reason?.querySelector('b')).toBeNull();
      expect(failed?.nextElementSibling).toBe(reason);
    });

    it('shows no reason line for a failed audit with no reason', () => {
      const { el } = setup({
        last: { ...LAST, status: 'failed', result: 'failed', failedDuring: 'claimed', counts: null, failureCategory: 'timed_out' },
      });

      expect(el.querySelector('.audit-strip__result--failed')).not.toBeNull();
      expect(el.querySelector('.audit-strip__failure-reason')).toBeNull();
    });

    it('shows no split and no count links for an audit with a null claimedAt', () => {
      const { el } = setup({
        last: { ...LAST, claimedAt: null, runStartedAt: null, summary: null, friction: [] },
      });

      expect(el.querySelector('.audit-strip__split')).toBeNull();
      expect(el.querySelector('.audit-strip__result a')).toBeNull();
      expect(text(el.querySelector('.audit-strip__result'))).toContain('4 withdrawn');
    });

    it('enters the outcome once an audit ends in view, not on load', () => {
      const loaded = setup();
      expect(loaded.el.querySelector('.audit-strip__outcome--enter')).toBeNull();

      const { el, set } = setup({ last: RUNNING });
      set(LAST);

      expect(el.querySelector('.audit-strip__outcome--enter')).not.toBeNull();
    });

    it('links a finished audit to its transcript', () => {
      const { el } = setup();

      expect(text(el.querySelector('fd-transcript-link button'))).toBe('Audit transcript');
    });

    it('shows no transcript link while the audit has no run', () => {
      const { el } = setup({ last: { ...LAST, workerRunId: null } });

      expect(el.querySelector('fd-transcript-link')).toBeNull();
    });
  });

  describe('schedule', () => {
    it('shows when the next audit is due in the short format', () => {
      const { el } = setup();

      expect(text(el.querySelector('.audit-strip__due'))).toBe('Next audit due Dec 7, 08:00');
      expect(el.querySelector('.audit-strip__due time')?.getAttribute('datetime')).toBe('2026-12-07T08:00:00Z');
    });

    it('says the first audit waits for 20 finished issues before any audit', () => {
      const { el } = setup({ last: null, schedule: schedule(null, { nextDueAt: null }) });

      expect(text(el.querySelector('.audit-strip__last'))).toBe('No audit yet');
      expect(text(el.querySelector('.audit-strip__due'))).toBe('First audit due once 20 issues finish');
    });

    it('says a due audit waits for a quiet queue', () => {
      const { el } = setup({ schedule: schedule(LAST, { waitingForQuietQueue: true }) });

      expect(text(el.querySelector('.audit-strip__waiting'))).toBe('Waiting for a quiet queue');
    });
  });

  describe('Run audit now', () => {
    it('disables it while Self-improvement is off and says why', () => {
      const { el, runButton } = setup({ switchOn: false });

      expect(runButton().disabled).toBe(true);
      expect(text(el.querySelector(`#${runButton().getAttribute('aria-describedby')}`))).toBe('Self-improvement is off');
    });

    it('loads the settings when none are held, keeping it disabled until they arrive', () => {
      const { runButton, loadSettings } = setup({ switchOn: null });

      expect(loadSettings).toHaveBeenCalledTimes(1);
      expect(runButton().disabled).toBe(true);
    });

    it('starts an audit without reloading the schedule', () => {
      const { fixture, runButton, runNow } = setup();

      runButton().click();
      fixture.detectChanges();

      expect(runNow).toHaveBeenCalledTimes(1);
    });

    it('shows the server\'s reason when it refuses to start an audit', () => {
      const { fixture, el, runButton } = setup({
        runNow: of<RunAuditOutcome>({ kind: 'refused', detail: 'An audit is already running; a new one can start once it ends.' }),
      });

      runButton().click();
      fixture.detectChanges();

      expect(text(el.querySelector('.audit-strip__error[role="alert"]'))).toBe(
        'An audit is already running; a new one can start once it ends.');
    });
  });
});
