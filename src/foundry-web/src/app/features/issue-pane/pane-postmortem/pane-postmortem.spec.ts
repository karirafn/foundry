import { TestBed } from '@angular/core/testing';
import { WritableSignal, signal } from '@angular/core';
import { Observable, Subject, of } from 'rxjs';
import { AgentActivity } from '../../../core/models/agent-activity.model';
import { GlobalSettingsResponse } from '../../../core/models/settings.model';
import { DispatchService } from '../../../core/services/dispatch.service';
import { SettingsService } from '../../../core/services/settings.service';
import { IssueSummary } from '../../issues/issue.model';
import { LifecycleStep } from '../../issues/lifecycle.model';
import { ConnectionStatus } from '../../../core/services/hub-connection';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { Diagnosis, DiagnosisLookup } from './diagnosis.model';
import { DiagnosisService } from './diagnosis.service';
import { PanePostmortemComponent } from './pane-postmortem';

function postmortemRun(overrides: Partial<AgentActivity> = {}): AgentActivity {
  return {
    workerRunId: 'run-pm',
    issueId: 'issue-1',
    role: 'postmortem',
    createdAt: '2026-01-01T00:00:00Z',
    lastEventAt: null,
    tasks: [],
    currentTask: null,
    completedTaskCount: 0,
    subagents: [],
    inFlightTool: null,
    tokens: { inputTokens: 0, outputTokens: null },
    backgroundTasks: [],
    ...overrides,
  };
}

const DIAGNOSIS: Diagnosis = {
  issueId: 'issue-1',
  workerRunId: 'run-pm',
  category: 'scope',
  summary: 'The issue bundled three changes.',
  evidence: [{ entryId: 'E1', definition: 'Rounds to merge', value: 3, runIds: [] }],
  friction: ['Tests ran twice'],
  diagnosedAt: '2026-12-01T10:00:00Z',
};

// A finished issue whose Post-mortem steps carry the given statuses.
function finished(
  queued: Partial<LifecycleStep>,
  postmortem: Partial<LifecycleStep>,
  overrides: Partial<IssueSummary> = {},
): IssueSummary {
  return {
    id: 'issue-1',
    issueNumber: 1,
    title: 'Finished issue',
    state: 'completed',
    repositorySlug: 'acme/api',
    detectedAt: '2026-12-01T09:00:00Z',
    url: 'https://github.com/acme/api/issues/1',
    stage: 'done',
    needsAction: false,
    awaitsDispatch: false,
    waitsOnBlockers: false,
    runKind: null,
    repositoryId: 'repo-1',
    enteredStateAt: '2026-01-01T00:00:00Z',
    round: 1,
    lifecycle: [
      { step: 'done', actor: 'code', status: 'current', phase: null },
      { step: 'postmortem_queued', actor: 'code', status: 'upcoming', phase: null, ...queued },
      { step: 'postmortem', actor: 'claude', status: 'upcoming', phase: null, ...postmortem },
    ],
    ...overrides,
  };
}

const NONE: DiagnosisLookup = { kind: 'none' };
const FOUND: DiagnosisLookup = { kind: 'found', diagnosis: DIAGNOSIS };

interface SetupOptions {
  runs?: AgentActivity[];
  lookups?: Observable<DiagnosisLookup>[];
  summary?: IssueSummary | null;
  selfImprovementEnabled?: boolean;
  dispatchPaused?: boolean;
  usageLimitResetsAt?: string;
}

function setup(options: SetupOptions = {}) {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Date'] });
  const roleRuns: WritableSignal<readonly AgentActivity[]> = signal(options.runs ?? []);
  const lookups = [...(options.lookups ?? [of(NONE)])];
  const getDiagnosis = vi.fn(() => lookups.length > 1 ? lookups.shift()! : lookups[0]);
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    imports: [PanePostmortemComponent],
    providers: [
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
      { provide: DiagnosisService, useValue: { getDiagnosis } },
      {
        provide: SettingsService,
        useValue: {
          settings: signal({
            selfImprovementEnabled: options.selfImprovementEnabled ?? true,
          } as GlobalSettingsResponse),
          loadSettings: vi.fn(),
        },
      },
    ],
  });
  TestBed.inject(DispatchService).updateFromSettings({
    isDispatchPaused: options.dispatchPaused ?? false,
    usageLimitResetsAt: options.usageLimitResetsAt ?? null,
    pausedHosts: [],
  } as unknown as GlobalSettingsResponse);
  const fixture = TestBed.createComponent(PanePostmortemComponent);
  fixture.componentRef.setInput('issueId', 'issue-1');
  fixture.componentRef.setInput('summary', options.summary ?? null);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, el, roleRuns, getDiagnosis };
}

function text(node: Element | null | undefined): string {
  return (node?.textContent ?? '').replace(/\s+/g, ' ').trim();
}

describe('PanePostmortemComponent', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  it('shows nothing when no post-mortem runs and none is stored', () => {
    // Act
    const { el } = setup();

    // Assert
    expect(el.querySelector('section')).toBeNull();
  });

  it('shows a Post-mortem section with the live activity while the post-mortem runs', () => {
    // Act
    const { el } = setup({ runs: [postmortemRun()] });

    // Assert
    const section = el.querySelector('section')!;
    expect(text(el.querySelector(`#${section.getAttribute('aria-labelledby')}`))).toBe('Post-mortem');
    expect(el.querySelector('fd-pane-activity')).not.toBeNull();
  });

  it('shows the live section from the claim, waiting for the first event with no elapsed time', () => {
    // Act
    const { el } = setup({ runs: [postmortemRun({ lastEventAt: null })] });

    // Assert
    expect(el.querySelector('section.pane-postmortem')).not.toBeNull();
    expect(text(el.querySelector('.pane-activity__waiting'))).toBe('Waiting for the first agent event.');
    expect(el.querySelector('.pane-activity__elapsed')).toBeNull();
    expect(el.querySelector('fd-log-view')).not.toBeNull();
  });

  it('ignores a post-mortem of another issue', () => {
    // Act
    const { el } = setup({ runs: [postmortemRun({ issueId: 'issue-2' })] });

    // Assert
    expect(el.querySelector('section')).toBeNull();
  });

  it('shows the stored diagnosis as category, summary, evidence and friction', () => {
    // Act
    const { el } = setup({ lookups: [of(FOUND)] });

    // Assert
    expect(text(el.querySelector('.pane-postmortem__category'))).toBe('scope');
    expect(text(el.querySelector('.pane-postmortem__summary'))).toBe('The issue bundled three changes.');
    expect(text(el.querySelector('.pane-postmortem__evidence'))).toContain('E1');
    expect(text(el.querySelector('.pane-postmortem__evidence'))).toContain('Rounds to merge');
    expect(text(el.querySelector('.pane-postmortem__evidence'))).toContain('3');
    expect(text(el.querySelector('.pane-postmortem__friction'))).toBe('Tests ran twice');
    expect(el.querySelector('fd-pane-activity')).toBeNull();
  });

  it('fetches the diagnosis again when the post-mortem ends, and announces it', () => {
    // Arrange
    const { fixture, el, roleRuns } = setup({ runs: [postmortemRun()], lookups: [of(NONE), of(FOUND)] });

    // Act
    roleRuns.set([]);
    fixture.detectChanges();

    // Assert
    expect(text(el.querySelector('.pane-postmortem__summary'))).toBe('The issue bundled three changes.');
    expect(text(el.querySelector('[aria-live="polite"]'))).toBe('Diagnosis ready');
  });

  it('retries a missing diagnosis every 3 seconds after the post-mortem ends', () => {
    // Arrange
    const { fixture, el, roleRuns, getDiagnosis } = setup({
      runs: [postmortemRun()],
      lookups: [of(NONE), of(NONE), of(NONE), of(FOUND)],
    });
    roleRuns.set([]);
    fixture.detectChanges();

    // Act
    vi.advanceTimersByTime(6_000);
    fixture.detectChanges();

    // Assert
    expect(getDiagnosis).toHaveBeenCalledTimes(4);
    expect(text(el.querySelector('.pane-postmortem__summary'))).toBe('The issue bundled three changes.');
  });

  it('stops retrying 60 seconds after the post-mortem ends and shows nothing', () => {
    // Arrange
    const { fixture, el, roleRuns, getDiagnosis } = setup({ runs: [postmortemRun()] });
    roleRuns.set([]);
    fixture.detectChanges();

    // Act
    vi.advanceTimersByTime(120_000);
    fixture.detectChanges();

    // Assert
    // One fetch on open, one when the run ends, then one per 3 s for 60 s.
    expect(getDiagnosis).toHaveBeenCalledTimes(2 + 20);
    expect(el.querySelector('section')).toBeNull();
  });
});

describe('PanePostmortemComponent post-mortem step', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  it.each([
    ['no_friction', 'No post-mortem: nothing in the runs needed a judgment. Reported friction goes to the weekly audit.'],
    ['switched_off', 'No post-mortem: Self-improvement was off.'],
    ['untracked', 'No post-mortem: finished before post-mortems were recorded.'],
  ] as const)('shows a skipped post-mortem with reason %s as its line', (reason, line) => {
    // Act
    const { el } = setup({
      summary: finished({ status: 'skipped' }, { status: 'skipped' }, { postmortemSkippedReason: reason }),
    });

    // Assert
    expect(text(el.querySelector('section .pane-postmortem__line'))).toBe(line);
  });

  it('shows a queued post-mortem waiting for a free slot with the time it has waited', () => {
    // Arrange
    const summary = finished({ status: 'current', phase: 'waiting' }, { status: 'upcoming' });

    // Act
    const { el } = setup({ summary });
    vi.setSystemTime(Date.parse('2026-01-01T00:05:00Z'));
    vi.advanceTimersByTime(1000);
    TestBed.tick();

    // Assert
    expect(text(el.querySelector('.pane-postmortem__line'))).toBe('Waiting for a free slot · 5m');
  });

  it('shows a post-mortem queued while Self-improvement is off as waiting for the switch', () => {
    // Act
    const { el } = setup({
      summary: finished({ status: 'current', phase: 'waiting' }, { status: 'upcoming' }),
      selfImprovementEnabled: false,
    });

    // Assert
    expect(text(el.querySelector('.pane-postmortem__line'))).toBe('Waiting: Self-improvement is off');
  });

  it('shows a post-mortem queued while dispatch is paused as waiting for the resume', () => {
    // Act
    const { el } = setup({
      summary: finished({ status: 'current', phase: 'waiting' }, { status: 'upcoming' }),
      dispatchPaused: true,
    });

    // Assert
    expect(text(el.querySelector('.pane-postmortem__line'))).toBe('Waiting: Dispatch is paused');
  });

  it('shows a post-mortem queued under a usage limit with the time dispatch resumes', () => {
    // Arrange
    const resumes = new Date(Date.now() + 3_600_000);

    // Act
    const { el } = setup({
      summary: finished({ status: 'current', phase: 'waiting' }, { status: 'upcoming' }),
      usageLimitResetsAt: resumes.toISOString(),
    });

    // Assert
    const hh = String(resumes.getHours()).padStart(2, '0');
    const mm = String(resumes.getMinutes()).padStart(2, '0');
    expect(text(el.querySelector('.pane-postmortem__line'))).toBe(`Waiting: Usage limit · resumes ${hh}:${mm}`);
  });

  it('shows a failed post-mortem with the label of its failure category', () => {
    // Act
    const { el } = setup({
      summary: finished(
        { status: 'done' },
        { status: 'current', phase: 'failed' },
        { postmortemFailureCategory: 'timed_out' },
      ),
    });

    // Assert
    expect(text(el.querySelector('section .pane-postmortem__line'))).toBe('Post-mortem failed: TIMED OUT');
  });

  it('shows a failed post-mortem with an unknown failure category as its token', () => {
    // Act
    const { el } = setup({
      summary: finished(
        { status: 'done' },
        { status: 'current', phase: 'failed' },
        { postmortemFailureCategory: 'brand_new_category' },
      ),
    });

    // Assert
    expect(text(el.querySelector('.pane-postmortem__line'))).toBe('Post-mortem failed: brand_new_category');
  });

  it.each([
    ['upcoming', 'upcoming'],
    ['off', 'off'],
  ] as const)('shows nothing while the post-mortem step is %s', (queuedStatus, status) => {
    // Act
    const { el } = setup({ summary: finished({ status: queuedStatus }, { status }) });

    // Assert
    expect(el.querySelector('section')).toBeNull();
  });

  it('shows the live activity and no line while the post-mortem runs', () => {
    // Act
    const { el } = setup({
      summary: finished({ status: 'done' }, { status: 'current', phase: 'running' }),
      runs: [postmortemRun()],
    });

    // Assert
    expect(el.querySelector('fd-pane-activity')).not.toBeNull();
    expect(el.querySelector('.pane-postmortem__line')).toBeNull();
  });
});
