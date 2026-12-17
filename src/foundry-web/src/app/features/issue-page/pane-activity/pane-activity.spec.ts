import { TestBed } from '@angular/core/testing';
import { WritableSignal, signal } from '@angular/core';
import { Subject } from 'rxjs';
import { AgentActivity } from '../../../core/models/agent-activity.model';
import { ConnectionStatus } from '../../../core/services/hub-connection';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { PaneActivityComponent } from './pane-activity';

const NOW = Date.parse('2026-11-13T12:00:00Z');

function activity(overrides: Partial<AgentActivity> = {}): AgentActivity {
  const tasks = [
    { id: '1', subject: 'Read the code', activeForm: 'Reading the code', status: 'completed' },
    { id: '2', subject: 'Write tests', activeForm: 'Writing tests', status: 'completed' },
    { id: '3', subject: 'Run unit tests', activeForm: 'Running unit tests', status: 'in_progress' },
    { id: '4', subject: 'Commit', activeForm: null, status: 'pending' },
  ];
  return {
    workerRunId: 'run-1',
    issueId: 'issue-1',
    role: 'implement',
    createdAt: '2026-01-01T00:00:00Z',
    lastEventAt: new Date(NOW - 12_000).toISOString(),
    tasks,
    currentTask: tasks[2],
    completedTaskCount: 2,
    subagents: [],
    inFlightTool: { name: 'Bash', target: null },
    tokens: { inputTokens: 100, outputTokens: null },
    backgroundTasks: [],
    ...overrides,
  };
}

interface Fakes {
  readonly activity: WritableSignal<AgentActivity | null>;
  readonly status: WritableSignal<ConnectionStatus>;
  readonly log: Subject<string>;
  readonly streamLog: ReturnType<typeof vi.fn>;
}

function setup(initial: AgentActivity | null = activity()) {
  vi.useFakeTimers({ now: NOW, toFake: ['Date', 'setInterval', 'clearInterval'] });
  const fakes: Fakes = {
    activity: signal(initial),
    status: signal('connected'),
    log: new Subject<string>(),
    streamLog: vi.fn(),
  };
  fakes.streamLog.mockImplementation(() => fakes.log.asObservable());
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    imports: [PaneActivityComponent],
    providers: [
      {
        provide: WorkerSignalRService,
        useValue: {
          agentActivityForIssue: () => fakes.activity(),
          connectionStatus: fakes.status,
          streamLog: fakes.streamLog,
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(PaneActivityComponent);
  fixture.componentRef.setInput('issueId', 'issue-1');
  fixture.componentRef.setInput('workerRunId', 'run-1');
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, el, fakes };
}

function text(node: Element | null | undefined): string {
  return (node?.textContent ?? '').replace(/\s+/g, ' ').trim();
}

describe('PaneActivityComponent', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  it('heads the section with an Activity heading that names it', () => {
    // Act
    const { el } = setup();

    // Assert
    const section = el.querySelector('section')!;
    const heading = el.querySelector(`#${section.getAttribute('aria-labelledby')}`);
    expect(heading?.tagName.toLowerCase()).toBe('h3');
    expect(text(heading?.querySelector('.pane-activity__title'))).toBe('Activity');
  });

  it('shows the current task with "task N of M"', () => {
    // Act
    const { el } = setup();

    // Assert
    expect(text(el.querySelector('.pane-activity__step'))).toBe('Running unit tests');
    expect(text(el.querySelector('.pane-activity__ordinal'))).toBe('task 3 of 4');
  });

  it('shows the step without an ordinal when the agent keeps no task list', () => {
    // Act
    const { el } = setup(activity({ tasks: [], currentTask: null, completedTaskCount: 0, inFlightTool: null }));

    // Assert
    expect(text(el.querySelector('.pane-activity__step'))).toBe('Working');
    expect(el.querySelector('.pane-activity__ordinal')).toBeNull();
    expect(el.querySelector('.pane-activity__bar')).toBeNull();
  });

  it('shows the in-flight tool and its target as the step when there is no current task', () => {
    // Act
    const { el } = setup(activity({
      tasks: [],
      currentTask: null,
      completedTaskCount: 0,
      inFlightTool: { name: 'Grep', target: 'screenshot' },
    }));

    // Assert
    expect(text(el.querySelector('.pane-activity__step'))).toBe('Grep screenshot');
    expect(el.querySelector('.pane-activity__ordinal')).toBeNull();
  });

  it('shows the in-flight tool name alone when it has no target', () => {
    // Act
    const { el } = setup(activity({ tasks: [], currentTask: null, completedTaskCount: 0, inFlightTool: { name: 'WebFetch', target: null } }));

    // Assert
    expect(text(el.querySelector('.pane-activity__step'))).toBe('WebFetch');
  });

  it('shows the in-flight tool when a task list exists but no task is current', () => {
    // Act
    const { el } = setup(activity({ currentTask: null, inFlightTool: { name: 'Read', target: '/workspace/src/A.cs' } }));

    // Assert
    expect(text(el.querySelector('.pane-activity__step'))).toBe('Read /workspace/src/A.cs');
  });

  it('keeps the subagent step over the in-flight tool while a subagent works', () => {
    // Act
    const { el } = setup(activity({
      tasks: [],
      currentTask: null,
      completedTaskCount: 0,
      subagents: [{ subagentType: 'Explore', description: null, lastTool: 'Grep', lastToolTarget: 'Foo' }],
      inFlightTool: { name: 'Grep', target: 'Foo' },
    }));

    // Assert
    expect(text(el.querySelector('.pane-activity__step'))).toBe('Explore subagent working');
  });

  it('keeps the current task as the step while a tool with a target is in flight', () => {
    // Act
    const { el } = setup(activity({ inFlightTool: { name: 'Bash', target: 'dotnet test' } }));

    // Assert
    expect(text(el.querySelector('.pane-activity__step'))).toBe('Running unit tests');
  });

  it('announces nothing new when only the in-flight tool changes', () => {
    // Arrange
    const noTask = { tasks: [], currentTask: null, completedTaskCount: 0 };
    const { fixture, el, fakes } = setup(activity({ ...noTask, inFlightTool: { name: 'Grep', target: 'screenshot' } }));
    const region = el.querySelector('.pane-activity__announcer');

    // Act
    fakes.activity.set(activity({ ...noTask, inFlightTool: { name: 'Read', target: '/workspace/a.ts' } }));
    fixture.detectChanges();

    // Assert
    expect(text(el.querySelector('.pane-activity__step'))).toBe('Read /workspace/a.ts');
    expect(text(region)).toBe('Working');
  });

  it('fills the hidden progress bar by the share of completed tasks', () => {
    // Act
    const { el } = setup();

    // Assert
    const bar = el.querySelector<HTMLElement>('.pane-activity__bar')!;
    expect(bar.getAttribute('aria-hidden')).toBe('true');
    expect(bar.querySelector<HTMLElement>('.pane-activity__fill')?.style.width).toBe('50%');
  });

  it('shows no tool line while a tool is in flight', () => {
    // Act
    const { el } = setup();

    // Assert
    expect(el.textContent).not.toContain('dotnet test --filter Board');
  });

  it('shows the time since the last event and advances it on the 5 s clock', () => {
    // Arrange
    const { fixture, el } = setup();
    expect(text(el.querySelector('.pane-activity__elapsed'))).toBe('last event 12s ago');

    // Act
    vi.advanceTimersByTime(5_000);
    fixture.detectChanges();

    // Assert
    expect(text(el.querySelector('.pane-activity__elapsed'))).toBe('last event 17s ago');
  });

  it('turns the elapsed text into a warning when the worker is silent', () => {
    // Act
    const { el } = setup(activity({ lastEventAt: new Date(NOW - 6 * 60_000).toISOString() }));

    // Assert
    const elapsed = el.querySelector('.pane-activity__elapsed');
    expect(text(elapsed)).toBe('silent 6m · Bash running');
    expect(elapsed?.classList.contains('pane-activity__elapsed--silent')).toBe(true);
    expect(el.querySelector('.pane-activity__bg-list')).toBeNull();
  });

  it('reads "waiting" past the threshold while background tasks run, and lists each in full', () => {
    // Act
    const { el } = setup(
      activity({
        lastEventAt: new Date(NOW - 7 * 60_000).toISOString(),
        backgroundTasks: [
          { taskType: 'local_bash', description: 'timeout 3000 dotnet test 2>&1 | tail -40' },
          { taskType: 'local_bash', description: ' ' },
        ],
      }),
    );

    // Assert
    const elapsed = el.querySelector('.pane-activity__elapsed');
    expect(text(elapsed)).toBe('waiting 7m');
    expect(elapsed?.classList.contains('pane-activity__elapsed--silent')).toBe(false);
    expect(text(el.querySelector('.pane-activity__bg-label'))).toBe('Waiting on 2 background tasks');
    const items = [...el.querySelectorAll('.pane-activity__bg-list li')].map((li) => text(li));
    expect(items).toEqual(['timeout 3000 dotnet test 2>&1 | tail -40', 'a background task']);
    expect(el.querySelector('.pane-activity__bg-list li:first-child code')).not.toBeNull();
    expect(el.querySelector('.pane-activity__bg-list li:last-child code')).toBeNull();
  });

  it('names a single background task in the singular', () => {
    // Act
    const { el } = setup(
      activity({
        lastEventAt: new Date(NOW - 7 * 60_000).toISOString(),
        backgroundTasks: [{ taskType: 'local_bash', description: 'dotnet test' }],
      }),
    );

    // Assert
    expect(text(el.querySelector('.pane-activity__bg-label'))).toBe('Waiting on 1 background task');
  });

  it('keeps the last-event text and no task list below the threshold while background tasks run', () => {
    // Act
    const { el } = setup(
      activity({ backgroundTasks: [{ taskType: 'local_bash', description: 'dotnet test' }] }),
    );

    // Assert
    expect(text(el.querySelector('.pane-activity__elapsed'))).toBe('last event 12s ago');
    expect(el.querySelector('.pane-activity__bg-list')).toBeNull();
  });

  it('says the connection is lost and freezes the elapsed text while disconnected', () => {
    // Arrange
    const { fixture, el, fakes } = setup();

    // Act
    fakes.status.set('reconnecting');
    vi.advanceTimersByTime(10_000);
    fixture.detectChanges();

    // Assert
    const note = el.querySelector('.pane-activity__stale');
    expect(text(note)).toBe('Connection lost — showing last known state');
    expect(text(el.querySelector('.pane-activity__elapsed'))).toBe('last event 12s ago');
  });

  it('announces step changes in one polite region, not clock ticks', () => {
    // Arrange
    const { fixture, el, fakes } = setup();
    const region = el.querySelector('[aria-live="polite"].pane-activity__announcer');
    expect(text(region)).toBe('Running unit tests, task 3 of 4');

    // Act
    vi.advanceTimersByTime(5_000);
    fakes.activity.set(activity({ tokens: { inputTokens: 999, outputTokens: null } }));
    fixture.detectChanges();
    const afterTick = text(region);
    const next = activity();
    fakes.activity.set(activity({ currentTask: next.tasks[3], completedTaskCount: 3 }));
    fixture.detectChanges();

    // Assert
    expect(afterTick).toBe('Running unit tests, task 3 of 4');
    expect(text(region)).toBe('Commit, task 4 of 4');
  });

  it('waits for the first agent event before showing a step', () => {
    // Act
    const { el } = setup(null);

    // Assert
    expect(text(el.querySelector('.pane-activity__waiting'))).toBe('Waiting for the first agent event.');
    expect(el.querySelector('.pane-activity__step')).toBeNull();
  });

  it('waits for the first agent event, with no elapsed time, for a run that has logged none yet', () => {
    // Act
    const { el } = setup(activity({ lastEventAt: null, tasks: [], currentTask: null, completedTaskCount: 0, inFlightTool: null }));

    // Assert
    expect(text(el.querySelector('.pane-activity__waiting'))).toBe('Waiting for the first agent event.');
    expect(el.querySelector('.pane-activity__step')).toBeNull();
    expect(el.querySelector('.pane-activity__elapsed')).toBeNull();
    expect(text(el.querySelector('.pane-activity__announcer'))).toBe('');
  });

  it('streams the live log collapsed behind Show log in a bounded region', () => {
    // Arrange
    const { fixture, el, fakes } = setup();

    // Act
    fakes.log.next('line one');
    fixture.detectChanges();

    // Assert
    expect(fakes.streamLog).toHaveBeenCalledWith('run-1');
    const log = el.querySelector<HTMLElement>('fd-log-view')!;
    expect(log.style.getPropertyValue('--fd-log-view-max-height')).toBe('16rem');
    const toggle = log.querySelector('.log-view__toggle')!;
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(text(toggle)).toContain('Show log');
    expect(Array.from(log.querySelectorAll('.log-view__line')).map((l) => l.textContent)).toEqual(['line one']);
  });

  it('streams the log once per run', () => {
    // Arrange
    const { fixture, fakes } = setup();

    // Act
    fakes.activity.set(activity({ tokens: { inputTokens: 500, outputTokens: null } }));
    fixture.detectChanges();

    // Assert
    expect(fakes.streamLog).toHaveBeenCalledTimes(1);
  });

  it('reads the activity by run when it is given no issue', () => {
    // Arrange
    vi.useFakeTimers({ now: NOW, toFake: ['Date', 'setInterval', 'clearInterval'] });
    const audit = activity({ workerRunId: 'run-audit', issueId: null, role: 'retrospective' });
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [PaneActivityComponent],
      providers: [
        {
          provide: WorkerSignalRService,
          useValue: {
            agentActivityForIssue: () => null,
            agentActivityForRun: (runId: string) => (runId === 'run-audit' ? audit : null),
            connectionStatus: signal<ConnectionStatus>('connected'),
            streamLog: () => new Subject<string>(),
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(PaneActivityComponent);

    // Act
    fixture.componentRef.setInput('workerRunId', 'run-audit');
    fixture.detectChanges();

    // Assert
    expect(text((fixture.nativeElement as HTMLElement).querySelector('.pane-activity__step'))).toBe('Running unit tests');
  });
});
