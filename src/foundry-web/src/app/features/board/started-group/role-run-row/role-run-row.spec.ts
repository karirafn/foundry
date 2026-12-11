import { Signal, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import {
  AGENT_SILENCE_THRESHOLD_MINUTES,
  AgentActivity,
} from '../../../../core/models/agent-activity.model';
import { WorkerSignalRService } from '../../../../core/services/worker-signalr.service';
import { RoleRunItem } from './role-run.model';
import { RoleRunRowComponent } from './role-run-row';

const POSTMORTEM: RoleRunItem = { workerRunId: 'run-pm', role: 'postmortem', issueId: 'issue-1' };

function activity(): AgentActivity {
  const task = { id: '1', subject: 'Read the packet', activeForm: 'Reading the packet', status: 'in_progress' };
  return {
    workerRunId: 'run-pm',
    issueId: 'issue-1',
    role: 'postmortem',
    createdAt: '2026-01-01T00:00:00Z',
    lastEventAt: null,
    tasks: [task],
    currentTask: task,
    completedTaskCount: 0,
    subagents: [],
    inFlightTool: null,
    tokens: { inputTokens: 0, outputTokens: null },
    backgroundTasks: [],
  };
}

const CLAIMED_AT = '2026-01-01T00:00:00Z';
const NOW = Date.parse(CLAIMED_AT) + 47_000;

/** A run published from its claim that has logged no agent event yet. */
function preparing(run: RoleRunItem): AgentActivity {
  return {
    ...activity(),
    workerRunId: run.workerRunId,
    issueId: run.issueId,
    role: run.role,
    createdAt: CLAIMED_AT,
    tasks: [],
    currentTask: null,
  };
}

function setup(
  item: RoleRunItem,
  issueNumber: number | null = 123,
  live: AgentActivity | null = activity(),
  source: Signal<AgentActivity | null> = signal(live),
) {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    imports: [RoleRunRowComponent],
    providers: [
      provideRouter([]),
      {
        provide: WorkerSignalRService,
        useValue: {
          agentActivityForRun: (id: string) => {
            const current = source();
            return id === current?.workerRunId ? current : null;
          },
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(RoleRunRowComponent);
  fixture.componentRef.setInput('item', item);
  fixture.componentRef.setInput('issueNumber', issueNumber);
  fixture.componentRef.setInput('now', NOW);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, el, button: el.querySelector('button')! };
}

/** The text a sighted reader sees: screen-reader-only phrasing left out. */
function visibleText(node: Element): string {
  const copy = node.cloneNode(true) as Element;
  copy.querySelectorAll('.sr-only').forEach((n) => n.remove());
  return copy.textContent!.replace(/\s+/g, ' ').trim();
}

describe('RoleRunRowComponent', () => {
  it('names a post-mortem row by its issue number and where it leads', () => {
    // Act
    const { button } = setup(POSTMORTEM);

    // Assert
    expect(button.textContent?.trim()).toBe('Post-mortem #123');
    expect(button.getAttribute('aria-label')).toBe('Post-mortem #123, open issue');
  });

  it('shows the run\'s live activity summary', () => {
    // Act
    const { el } = setup(POSTMORTEM);

    // Assert
    expect(el.querySelector('.role-run-row__summary')?.textContent?.trim()).toBe('main agent · Reading the packet (0/1)');
  });

  it('reads Preparing with the time since its claim while a post-mortem has logged no event', () => {
    // Act
    const { el } = setup(POSTMORTEM, 123, preparing(POSTMORTEM));

    // Assert
    expect(el.querySelector('.role-run-row__summary')?.textContent?.trim()).toBe('Preparing · 47s');
  });

  it('shows the live activity line once the run has logged an event', () => {
    // Arrange
    const logged: AgentActivity = { ...preparing(POSTMORTEM), lastEventAt: '2026-01-01T00:00:40Z' };

    // Act
    const { el } = setup(POSTMORTEM, 123, logged);

    // Assert
    expect(el.querySelector('.role-run-row__summary')?.textContent?.trim()).toBe('main agent');
  });

  it('emits open with its button when a post-mortem row is pressed', () => {
    // Arrange
    const { fixture, button } = setup(POSTMORTEM);
    const opened: HTMLElement[] = [];
    fixture.componentInstance.open.subscribe((b) => opened.push(b));

    // Act
    button.click();

    // Assert
    expect(opened).toEqual([button]);
  });

  it('shows the running time since its claim and the last event below the status', () => {
    // Arrange
    const logged: AgentActivity = { ...activity(), lastEventAt: '2026-01-01T00:00:40Z' };

    // Act
    const { el } = setup(POSTMORTEM, 123, logged);

    // Assert
    expect(visibleText(el.querySelector('.role-run-row__live')!)).toBe('running 47s · last event 7s ago');
  });

  it('marks a run silent past the silence threshold, as lifecycle rows do', () => {
    // Arrange
    const quiet: AgentActivity = { ...activity(), lastEventAt: CLAIMED_AT };
    const later = NOW + AGENT_SILENCE_THRESHOLD_MINUTES * 60_000;

    // Act
    const { fixture, el } = setup(POSTMORTEM, 123, quiet);
    fixture.componentRef.setInput('now', later);
    fixture.detectChanges();

    // Assert
    expect(el.querySelector('.last-event__event--silent')?.textContent?.trim()).toBe('silent 5m');
    expect(el.querySelector('.role-run-row--silent')).not.toBeNull();
  });

  it('reads the agent, tool and target for a run with no task list', () => {
    // Arrange
    const grep: AgentActivity = {
      ...preparing(POSTMORTEM),
      lastEventAt: '2026-01-01T00:00:40Z',
      inFlightTool: { name: 'Grep', target: 'screenshot' },
    };

    // Act
    const { el } = setup(POSTMORTEM, 123, grep);

    // Assert
    expect(el.querySelector('.role-run-row__summary')?.textContent?.trim()).toBe('main agent · Grep screenshot');
  });

  it('shows nothing below the title while an unclaimed run has no Agent Activity', () => {
    // Act
    const { el } = setup(POSTMORTEM, 123, null);

    // Assert
    expect(el.querySelector('.role-run-row__status')).toBeNull();
  });

  it('remakes the status line, so it fades in, when the phase changes', () => {
    // Arrange
    const live = signal<AgentActivity | null>(preparing(POSTMORTEM));
    const { fixture, el } = setup(POSTMORTEM, 123, null, live);
    const before = el.querySelector('.role-run-row__summary');

    // Act
    live.set({ ...preparing(POSTMORTEM), lastEventAt: '2026-01-01T00:00:40Z' });
    fixture.detectChanges();

    // Assert
    const after = el.querySelector('.role-run-row__summary');
    expect(after?.textContent?.trim()).toBe('main agent');
    expect(after).not.toBe(before);
  });
});
