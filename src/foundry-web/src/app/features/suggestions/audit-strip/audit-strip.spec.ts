import { TestBed } from '@angular/core/testing';
import { WritableSignal, signal } from '@angular/core';
import { Observable, Subject, of } from 'rxjs';
import { AgentActivity } from '../../../core/models/agent-activity.model';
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
  claimedAt: null,
  runStartedAt: null,
  sourceHost: null,
  sourceUnavailableReason: null,
  endedAt: '2026-11-30T08:40:00Z',
  result: 'completed',
  failureCategory: null,
  counts: { new: 4, resighted: 2, withdrawn: 0, reverts: 1, dropped: 0 },
};

function schedule(overrides: Partial<RetrospectiveSchedule> = {}): RetrospectiveSchedule {
  return {
    lastAuditAt: LAST.startedAt,
    running: false,
    nextDueAt: '2026-12-07T08:00:00Z',
    issuesFinishedSince: 12,
    waitingForQuietQueue: false,
    lastAudit: LAST,
    ...overrides,
  };
}

function audit(): AgentActivity {
  return {
    workerRunId: 'run-audit-2',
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
  readonly schedules?: (RetrospectiveSchedule | null)[];
  readonly runs?: AgentActivity[];
  readonly switchOn?: boolean | null;
  readonly runNow?: Observable<RunAuditOutcome>;
}

function setup(options: Options = {}) {
  const schedules = [...(options.schedules ?? [schedule()])];
  const scheduleFn = vi.fn(() => of(schedules.length > 1 ? schedules.shift()! : schedules[0]));
  const runNow = vi.fn(() => options.runNow ?? of<RunAuditOutcome>({ kind: 'started' }));
  const roleRuns: WritableSignal<readonly AgentActivity[]> = signal(options.runs ?? []);
  const switchOn = options.switchOn === undefined ? true : options.switchOn;
  const settings = signal(switchOn === null ? null : { selfImprovementEnabled: switchOn });
  const loadSettings = vi.fn(() => Promise.resolve('loaded'));
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    imports: [AuditStripComponent],
    providers: [
      { provide: AuditScheduleService, useValue: { schedule: scheduleFn, runNow } },
      { provide: SettingsService, useValue: { settings, loadSettings } },
      { provide: WorkerRunService, useValue: { getLog: () => of('line') } },
      {
        provide: WorkerSignalRService,
        useValue: {
          roleRuns,
          agentActivityForRun: (id: string) => roleRuns().find((r) => r.workerRunId === id) ?? null,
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
  return { fixture, el, roleRuns, scheduleFn, runNow, loadSettings, runButton };
}

function text(node: Element | null | undefined): string {
  return (node?.textContent ?? '').replace(/\s+/g, ' ').trim();
}

describe('AuditStripComponent', () => {
  it('is a region labelled Audit status', () => {
    // Act
    const { el } = setup();

    // Assert
    const section = el.querySelector('section')!;
    expect(text(el.querySelector(`#${section.getAttribute('aria-labelledby')}`))).toBe('Audit status');
  });

  it('shows the last audit\'s time and result, and when the next is due', () => {
    // Act
    const { el } = setup();

    // Assert
    expect(text(el.querySelector('.audit-strip__last'))).toContain('Last audit');
    expect(text(el.querySelector('.audit-strip__result'))).toBe('4 new, 2 re-sighted, 1 revert proposed');
    expect(el.querySelector('.audit-strip__last time')?.getAttribute('datetime')).toBe(LAST.startedAt);
    expect(text(el.querySelector('.audit-strip__due'))).toContain('Next audit due');
    expect(el.querySelector('.audit-strip__due time')?.getAttribute('datetime')).toBe('2026-12-07T08:00:00Z');
  });

  it('links a finished audit to its transcript', () => {
    // Act
    const { el } = setup();

    // Assert
    expect(text(el.querySelector('fd-transcript-link button'))).toBe('Audit transcript');
  });

  it('shows no transcript link while the last audit\'s run has not started', () => {
    // Act
    const { el } = setup({ schedules: [schedule({ lastAudit: { ...LAST, workerRunId: null } })] });

    // Assert
    expect(el.querySelector('fd-transcript-link')).toBeNull();
  });

  it('says the first audit waits for 20 finished issues before any audit', () => {
    // Act
    const { el } = setup({ schedules: [schedule({ lastAudit: null, lastAuditAt: null, nextDueAt: null })] });

    // Assert
    expect(text(el.querySelector('.audit-strip__last'))).toBe('No audit yet');
    expect(text(el.querySelector('.audit-strip__due'))).toBe('First audit due once 20 issues finish');
  });

  it('says a due audit waits for a quiet queue', () => {
    // Act
    const { el } = setup({ schedules: [schedule({ waitingForQuietQueue: true })] });

    // Assert
    expect(text(el.querySelector('.audit-strip__waiting'))).toBe('Waiting for a quiet queue');
  });

  it('shows the live activity while an audit runs, and disables Run audit now', () => {
    // Act
    const { el, runButton } = setup({ runs: [audit()] });

    // Assert
    expect(el.querySelector('fd-pane-activity')).not.toBeNull();
    expect(el.querySelector('.audit-strip__last')).toBeNull();
    expect(runButton().disabled).toBe(true);
    expect(text(el.querySelector('[aria-live="polite"]'))).toBe('Audit running');
  });

  it('shows an audit published from its claim as live, waiting for its first event', () => {
    // Act
    const { el } = setup({ runs: [{ ...audit(), lastEventAt: null }] });

    // Assert
    expect(text(el.querySelector('.pane-activity__waiting'))).toBe('Waiting for the first agent event.');
    expect(el.querySelector('.pane-activity__elapsed')).toBeNull();
    expect(el.querySelector('.audit-strip__line')).toBeNull();
  });

  it('disables Run audit now while the schedule says an audit runs before its activity arrives', () => {
    // Act
    const { el, runButton } = setup({ schedules: [schedule({ running: true })] });

    // Assert
    expect(text(el.querySelector('.audit-strip__line'))).toBe('Audit starting…');
    expect(runButton().disabled).toBe(true);
  });

  it('disables Run audit now while Self-improvement is off and says why', () => {
    // Act
    const { el, runButton } = setup({ switchOn: false });

    // Assert
    expect(runButton().disabled).toBe(true);
    expect(text(el.querySelector(`#${runButton().getAttribute('aria-describedby')}`))).toBe('Self-improvement is off');
  });

  it('loads the settings when none are held, keeping Run audit now disabled until they arrive', () => {
    // Act
    const { runButton, loadSettings } = setup({ switchOn: null });

    // Assert
    expect(loadSettings).toHaveBeenCalled();
    expect(runButton().disabled).toBe(true);
  });

  it('starts an audit and reads the schedule again', () => {
    // Arrange
    const { fixture, runButton, runNow, scheduleFn } = setup();

    // Act
    runButton().click();
    fixture.detectChanges();

    // Assert
    expect(runNow).toHaveBeenCalledTimes(1);
    expect(scheduleFn).toHaveBeenCalledTimes(2);
  });

  it('shows the server\'s reason when it refuses to start an audit', () => {
    // Arrange
    const { fixture, el, runButton } = setup({
      runNow: of<RunAuditOutcome>({ kind: 'refused', detail: 'An audit is already running; a new one can start once it ends.' }),
    });

    // Act
    runButton().click();
    fixture.detectChanges();

    // Assert
    expect(text(el.querySelector('.audit-strip__error[role="alert"]'))).toBe(
      'An audit is already running; a new one can start once it ends.');
  });

  it('reads the schedule again when an audit starts and when it ends', () => {
    // Arrange
    const { fixture, roleRuns, scheduleFn } = setup();

    // Act
    roleRuns.set([audit()]);
    fixture.detectChanges();
    roleRuns.set([]);
    fixture.detectChanges();

    // Assert
    expect(scheduleFn).toHaveBeenCalledTimes(3);
  });
});
