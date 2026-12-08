import { Signal, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import {
  AGENT_SILENCE_THRESHOLD_MINUTES,
  AgentActivity,
} from '../../../../core/models/agent-activity.model';
import { WorkerSignalRService } from '../../../../core/services/worker-signalr.service';
import { RoleRunItem } from './role-run.model';
import { RoleRunRowComponent } from './role-run-row';

const POSTMORTEM: RoleRunItem = { workerRunId: 'run-pm', role: 'postmortem', issueId: 'issue-1', claimedAt: null };
const AUDIT: RoleRunItem = { workerRunId: 'run-audit', role: 'retrospective', issueId: null, claimedAt: null };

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

  it('reads Preparing with the time since its claim while an audit has logged no event', () => {
    // Act
    const { el } = setup(AUDIT, null, preparing(AUDIT));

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

  it('opens the Suggestions tab when an audit row is pressed', () => {
    // Arrange
    const { fixture, button } = setup(AUDIT, null);
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    const opened: HTMLElement[] = [];
    fixture.componentInstance.open.subscribe((b) => opened.push(b));

    // Act
    button.click();

    // Assert
    expect(navigate).toHaveBeenCalledWith('/suggestions');
    expect(opened).toEqual([]);
    expect(button.getAttribute('aria-label')).toBe('Audit, open Suggestions');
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
      ...preparing(AUDIT),
      lastEventAt: '2026-01-01T00:00:40Z',
      inFlightTool: { name: 'Grep', target: 'screenshot' },
    };

    // Act
    const { el } = setup(AUDIT, null, grep);

    // Assert
    expect(el.querySelector('.role-run-row__summary')?.textContent?.trim()).toBe('main agent · Grep screenshot');
  });

  it('reads Preparing from the snapshot claim while a claimed audit has no Agent Activity yet', () => {
    // Arrange
    const claimed: RoleRunItem = { ...AUDIT, claimedAt: CLAIMED_AT };

    // Act
    const { el } = setup(claimed, null, null);

    // Assert
    expect(el.querySelector('.role-run-row__summary')?.textContent?.trim()).toBe('Preparing · 47s');
    expect(el.querySelector('.role-run-row__live')).toBeNull();
  });

  it('times a running audit from the snapshot claim rather than its Agent Activity', () => {
    // Arrange
    const claimed: RoleRunItem = { ...AUDIT, claimedAt: '2026-01-01T00:00:30Z' };
    const logged: AgentActivity = { ...preparing(AUDIT), lastEventAt: '2026-01-01T00:00:40Z' };

    // Act
    const { el } = setup(claimed, null, logged);

    // Assert
    expect(el.querySelector('.role-run-row__live')?.textContent).toContain('running 17s');
  });

  it('shows nothing below the title while an unclaimed run has no Agent Activity', () => {
    // Act
    const { el } = setup(AUDIT, null, null);

    // Assert
    expect(el.querySelector('.role-run-row__status')).toBeNull();
  });

  it('turns an arc before the title of an audit row only', () => {
    // Act
    const audit = setup(AUDIT, null).el.querySelector('.role-run-row__arc');
    const postmortem = setup(POSTMORTEM).el.querySelector('.role-run-row__arc');

    // Assert
    expect(audit).not.toBeNull();
    expect(postmortem).toBeNull();
  });

  it('names an audit row fd-card-audit for the glide, and a post-mortem row nothing', () => {
    // Act
    const audit = setup(AUDIT, null).fixture.nativeElement as HTMLElement;
    const postmortem = setup(POSTMORTEM).fixture.nativeElement as HTMLElement;

    // Assert
    expect(audit.style.getPropertyValue('view-transition-name')).toBe('fd-card-audit');
    expect(postmortem.style.getPropertyValue('view-transition-name')).toBe('');
  });

  it('remakes the status line, so it fades in, when the phase changes', () => {
    // Arrange
    const live = signal<AgentActivity | null>(preparing(AUDIT));
    const { fixture, el } = setup(AUDIT, null, null, live);
    const before = el.querySelector('.role-run-row__summary');

    // Act
    live.set({ ...preparing(AUDIT), lastEventAt: '2026-01-01T00:00:40Z' });
    fixture.detectChanges();

    // Assert
    const after = el.querySelector('.role-run-row__summary');
    expect(after?.textContent?.trim()).toBe('main agent');
    expect(after).not.toBe(before);
  });
});
