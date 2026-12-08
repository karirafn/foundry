import { Component, input, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { page } from 'vitest/browser';
import { AgentActivity } from '../../../../core/models/agent-activity.model';
import { WorkerSignalRService } from '../../../../core/services/worker-signalr.service';
import { RoleRunItem } from './role-run.model';
import { RoleRunRowComponent } from './role-run-row';

const LONG_STEP = `Reading the metrics packet and the source of every module ${'Supercalifragilistic'.repeat(4)}`;

const LONG_TARGET = `/workspace/${'a'.repeat(109)}…`;

function activity(overrides: Partial<AgentActivity> = {}): AgentActivity {
  const task = { id: '1', subject: LONG_STEP, activeForm: LONG_STEP, status: 'in_progress' };
  return {
    workerRunId: 'run-audit',
    issueId: null,
    role: 'retrospective',
    createdAt: '2026-01-01T00:00:00Z',
    lastEventAt: null,
    tasks: [task],
    currentTask: task,
    completedTaskCount: 0,
    subagents: [],
    inFlightTool: null,
    tokens: { inputTokens: 0, outputTokens: null },
    backgroundTasks: [],
    ...overrides,
  };
}

@Component({
  selector: 'fd-role-run-row-layout-host',
  imports: [RoleRunRowComponent],
  template: `<div style="padding: 24px"><fd-role-run-row [item]="item()" [issueNumber]="1234567" [now]="now" /></div>`,
})
class HostComponent {
  readonly item = input.required<RoleRunItem>();
  readonly now = Date.parse('2026-01-01T00:10:00Z');
}

function render(item: RoleRunItem, live: AgentActivity = activity()): HTMLElement {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: WorkerSignalRService, useValue: { agentActivityForRun: () => live, roleRuns: signal([]) } },
    ],
  });
  const fixture = TestBed.createComponent(HostComponent);
  fixture.componentRef.setInput('item', item);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

function luminance(rgb: string): number {
  const [r, g, b] = (rgb.match(/[\d.]+/g) ?? []).slice(0, 3).map((v) => {
    const c = Number(v) / 255;
    return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
  });
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

function contrast(foreground: Element, background: Element): number {
  const a = luminance(getComputedStyle(foreground).color);
  const b = luminance(getComputedStyle(background).backgroundColor);
  return (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05);
}

const AUDIT: RoleRunItem = { workerRunId: 'run-audit', role: 'retrospective', issueId: null, claimedAt: null };
const POSTMORTEM: RoleRunItem = { workerRunId: 'run-pm', role: 'postmortem', issueId: 'issue-1', claimedAt: null };

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('role run row layout', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  it.each([360, 1280])('fits a long status in the row at %ipx without scrolling', async (width) => {
    // Arrange
    await page.viewport(width, 800);

    // Act
    const el = render(AUDIT);

    // Assert
    const row = el.querySelector<HTMLElement>('.role-run-row')!;
    expect(row.scrollWidth).toBeLessThanOrEqual(row.clientWidth);
    expect(document.documentElement.scrollWidth).toBeLessThanOrEqual(width);
  });

  it.each([360, 1280])('fits an unbroken tool target in the row at %ipx without scrolling', async (width) => {
    // Arrange
    await page.viewport(width, 800);
    const noTaskList = activity({
      lastEventAt: '2026-01-01T00:00:05Z',
      tasks: [],
      currentTask: null,
      inFlightTool: { name: 'Read', target: LONG_TARGET },
    });

    // Act
    const el = render(AUDIT, noTaskList);

    // Assert
    const row = el.querySelector<HTMLElement>('.role-run-row')!;
    expect(row.querySelector('.role-run-row__status')?.textContent).toContain(LONG_TARGET);
    expect(row.scrollWidth).toBeLessThanOrEqual(row.clientWidth);
    expect(document.documentElement.scrollWidth).toBeLessThanOrEqual(width);
  });

  it.each([360, 1280])('makes the whole row a target of at least 44px at %ipx', async (width) => {
    // Arrange
    await page.viewport(width, 800);

    // Act
    const el = render(POSTMORTEM);

    // Assert
    const button = el.querySelector<HTMLElement>('.role-run-row__title')!;
    const target = getComputedStyle(button, '::after');
    const row = el.querySelector<HTMLElement>('.role-run-row')!;
    expect(target.position).toBe('absolute');
    expect(row.getBoundingClientRect().height).toBeGreaterThanOrEqual(44);
  });

  it('keeps the label and the status at AA contrast on the card', async () => {
    // Act
    const el = render(AUDIT);

    // Assert
    const row = el.querySelector('.role-run-row')!;
    expect(contrast(el.querySelector('.role-run-row__title')!, row)).toBeGreaterThanOrEqual(4.5);
    expect(contrast(el.querySelector('.role-run-row__status')!, row)).toBeGreaterThanOrEqual(4.5);
  });

  it.each([390, 1280])('fits the running line with a long background task at %ipx without scrolling', async (width) => {
    // Arrange
    await page.viewport(width, 800);
    const waiting = activity({
      lastEventAt: '2025-12-31T23:00:00Z',
      backgroundTasks: [
        { taskType: 'local_bash', description: `npm run build -- ${'--a-very-long-flag '.repeat(10)}` },
        { taskType: 'local_bash', description: 'dotnet test' },
      ],
    });

    // Act
    const el = render(AUDIT, waiting);

    // Assert
    const row = el.querySelector<HTMLElement>('.role-run-row')!;
    expect(row.querySelector('.role-run-row__live')?.textContent).toContain('waiting on');
    expect(row.scrollWidth).toBeLessThanOrEqual(row.clientWidth);
    expect(document.documentElement.scrollWidth).toBeLessThanOrEqual(width);
  });

  it('turns only the arc of an audit row, as its one looping motion', async () => {
    // Act
    const el = render(AUDIT);

    // Assert
    const row = el.querySelector<HTMLElement>('.role-run-row')!;
    const looping = [row, ...row.querySelectorAll('*')].filter(
      (node) => getComputedStyle(node).animationIterationCount === 'infinite',
    );
    expect(looping.map((node) => node.className)).toEqual(['role-run-row__arc']);
    expect(getComputedStyle(looping[0]).animationName).toBe('fd-rail-spin');
  });
});
