import { TestBed } from '@angular/core/testing';
import { WritableSignal, signal } from '@angular/core';
import { Observable, Subject, of } from 'rxjs';
import { AgentActivity } from '../../../core/models/agent-activity.model';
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

const NONE: DiagnosisLookup = { kind: 'none' };
const FOUND: DiagnosisLookup = { kind: 'found', diagnosis: DIAGNOSIS };

function setup(options: { runs?: AgentActivity[]; lookups?: Observable<DiagnosisLookup>[] } = {}) {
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
    ],
  });
  const fixture = TestBed.createComponent(PanePostmortemComponent);
  fixture.componentRef.setInput('issueId', 'issue-1');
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
