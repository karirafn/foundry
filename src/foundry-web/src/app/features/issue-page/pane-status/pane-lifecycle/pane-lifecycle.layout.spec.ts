import { Component, input, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { page } from 'vitest/browser';
import { AgentActivity, AgentTaskItem } from '../../../../core/models/agent-activity.model';
import { WorkerSignalRService } from '../../../../core/services/worker-signalr.service';
import { LifecycleStep } from '../../../issues/lifecycle.model';
import { PaneLifecycleComponent } from './pane-lifecycle';

// A full merge-on path, implementing in round 2, with a step this dashboard has no copy for.
const LIFECYCLE: readonly LifecycleStep[] = [
  { step: 'detected', actor: 'code', status: 'done', phase: null },
  { step: 'triage_queued', actor: 'code', status: 'done', phase: null },
  { step: 'triage', actor: 'claude', status: 'done', phase: null },
  { step: 'queued', actor: 'code', status: 'done', phase: null },
  { step: 'implement', actor: 'claude', status: 'current', phase: 'running' },
  { step: 'publish', actor: 'code', status: 'upcoming', phase: null },
  { step: 'rebase', actor: 'code', status: 'upcoming', phase: null },
  { step: 'checks', actor: 'code', status: 'upcoming', phase: null },
  { step: 'review_queued', actor: 'code', status: 'upcoming', phase: null },
  { step: 'review', actor: 'claude', status: 'upcoming', phase: null },
  { step: 'your_review', actor: 'person', status: 'upcoming', phase: null },
  {
    step: 'a_future_step_whose_label_is_long_enough_to_wrap_in_a_narrow_pane',
    actor: 'person',
    status: 'upcoming',
    phase: null,
  },
  { step: 'merge', actor: 'code', status: 'off', phase: null },
  { step: 'done', actor: 'code', status: 'upcoming', phase: null },
];

const TASKS: readonly AgentTaskItem[] = Array.from({ length: 30 }, (_, i) => ({
  id: `${i + 1}`,
  subject: `Task ${i + 1}: a subject long enough that it has to truncate inside the pane`,
  activeForm: `Working on task ${i + 1}, a description long enough to truncate as well`,
  status: i < 20 ? 'completed' : i === 20 ? 'in_progress' : 'pending',
}));

const ACTIVITY: AgentActivity = {
  workerRunId: 'run-1',
  issueId: 'abc',
  role: 'implement',
  createdAt: '2026-01-01T00:00:00Z',
  lastEventAt: null,
  tasks: TASKS,
  currentTask: TASKS[20],
  completedTaskCount: 20,
  subagents: [{ subagentType: 'developer', description: null, lastTool: null, lastToolTarget: null }],
  inFlightTool: null,
  tokens: { inputTokens: 0, outputTokens: null },
  backgroundTasks: [],
};

@Component({
  selector: 'fd-pane-lifecycle-layout-host',
  imports: [PaneLifecycleComponent],
  template: `<div class="host" [style.width.px]="width()">
    <fd-pane-lifecycle
      issueId="abc"
      [lifecycle]="lifecycle"
      [round]="2"
      enteredAt="2026-01-01T00:00:00Z"
    />
  </div>`,
})
class HostComponent {
  readonly width = input.required<number>();
  readonly lifecycle = LIFECYCLE;
}

async function render(width: number): Promise<HTMLElement> {
  // The rail compacts on the viewport's width, so the viewport is the page the section sits in.
  await page.viewport(width + 48, 900);
  TestBed.configureTestingModule({
    providers: [
      {
        provide: WorkerSignalRService,
        useValue: { agentActivityForIssue: signal(ACTIVITY).asReadonly() },
      },
    ],
  });
  const fixture = TestBed.createComponent(HostComponent);
  fixture.componentRef.setInput('width', width);
  await fixture.whenStable();
  return (fixture.nativeElement as HTMLElement).querySelector('.host') as HTMLElement;
}

function box(el: Element | null): DOMRect {
  return el!.getBoundingClientRect();
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
// The issue page's content width at a 1200px page, at a 760px viewport and at a 320px phone.
describe('pane lifecycle layout', () => {
  it.each([1144, 704, 264])('fits %ipx without scrolling sideways', async (width) => {
    // Act
    const host = await render(width);

    // Assert
    const right = box(host).right + 0.5;
    const outside = Array.from(host.querySelectorAll('*')).filter(
      (el) => !el.closest('.sr-only') && box(el).width > 0 && box(el).right > right,
    );
    expect(outside.map((el) => el.className)).toEqual([]);
    expect(host.scrollWidth).toBeLessThanOrEqual(host.clientWidth);
  });

  it.each([1144, 264])('puts every node on one row across the full width at %ipx', async (width) => {
    // Act
    const host = await render(width);

    // Assert
    const nodes = Array.from(host.querySelectorAll('.rail__node'));
    const middles = new Set(nodes.map((n) => Math.round(box(n).top + box(n).height / 2)));
    expect(middles.size).toBe(1);
    const lefts = nodes.map((n) => box(n).left);
    expect(lefts).toEqual([...lefts].sort((a, b) => a - b));
    expect(box(nodes[nodes.length - 1]).right - box(nodes[0]).left).toBeGreaterThan(width * 0.8);
  });

  it('names every step under its node and leaves the current one out of the caption on a wide page', async () => {
    // Act
    const host = await render(1144);

    // Assert
    expect(box(host.querySelector('li[aria-current="step"] .rail__label')).height).toBeGreaterThan(0);
    expect(getComputedStyle(host.querySelector('.pane-lifecycle__current')!).display).toBe('none');
    const caption = box(host.querySelector('.pane-lifecycle__caption'));
    expect(caption.top).toBeGreaterThanOrEqual(box(host.querySelector('fd-lifecycle-rail')).bottom - 0.5);
  });

  it('drops the step labels below 760px and names the current step in the caption under the rail', async () => {
    // Act
    const host = await render(704);

    // Assert
    expect(getComputedStyle(host.querySelector('.rail__label')!).display).toBe('none');
    const current = host.querySelector('.pane-lifecycle__current')!;
    expect(box(current).height).toBeGreaterThan(0);
    expect(current.textContent?.trim()).toBe('Implement');
    expect(box(current).top).toBeGreaterThanOrEqual(box(host.querySelector('fd-lifecycle-rail')).bottom - 0.5);
  });

  it('puts the task list under the rail, scrolling past 14rem', async () => {
    // Act
    const host = await render(1144);

    // Assert
    const list = host.querySelector<HTMLElement>('.task-list')!;
    expect(box(list).top).toBeGreaterThan(box(host.querySelector('fd-lifecycle-rail')).bottom);
    expect(box(list).height).toBeLessThanOrEqual(14 * 16 + 0.5);
    expect(list.scrollHeight).toBeGreaterThan(list.clientHeight);
    expect(box(host.querySelector('.pane-lifecycle__toggle')).height).toBeGreaterThanOrEqual(32);
  });
});
