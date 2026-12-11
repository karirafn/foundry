import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { page } from 'vitest/browser';
import { DispatchCapacityService } from '../../../core/services/dispatch-capacity.service';
import { DispatchService } from '../../../core/services/dispatch.service';
import { SettingsService } from '../../../core/services/settings.service';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { IssueService } from '../../issues/issue.service';
import { IssueSummary } from '../../issues/issue.model';
import { LifecycleStep } from '../../issues/lifecycle.model';
import { ItemView } from '../board-state.service';
import { StartedItem } from '../board.model';
import { StartedGroupComponent } from './started-group';

const STEPS: readonly LifecycleStep[] = [
  { step: 'detected', actor: 'code', status: 'done', phase: null },
  { step: 'triage', actor: 'claude', status: 'done', phase: null },
  { step: 'implement', actor: 'claude', status: 'current', phase: 'running' },
  { step: 'publish', actor: 'code', status: 'upcoming', phase: null },
];

function started(n: number, holdsSlot: boolean): ItemView<StartedItem> {
  const issue: IssueSummary = {
    id: `w${n}`,
    issueNumber: 1000 + n,
    title: 'A title long enough to overflow the title column of the row '.repeat(3),
    state: 'in_progress',
    repositorySlug: 'acme/api',
    detectedAt: '2026-01-01T00:00:00Z',
    url: 'https://github.com/acme/api/issues/1',
    stage: 'implement',
    needsAction: false,
    awaitsDispatch: false,
    waitsOnBlockers: false,
    runKind: 'fresh',
    repositoryId: 'repo-1',
    enteredStateAt: '2026-01-01T00:00:00Z',
    startedAt: '2026-01-01T00:00:00Z',
    holdsSlot,
    round: 2,
    lifecycle: STEPS,
  };
  return {
    band: 'started',
    issue,
    stage: 'implement',
    runKind: 'fresh',
    phase: 'live',
    moved: false,
    arrived: false,
  };
}

function render(items: readonly ItemView<StartedItem>[], occupiedSlots: number): HTMLElement {
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      {
        provide: DispatchCapacityService,
        useValue: {
          capacity: signal({ maxConcurrent: 6, occupiedSlots }),
          loadError: signal(null),
          load: () => Promise.resolve('loaded'),
        },
      },
      {
        provide: WorkerSignalRService,
        useValue: {
          roleRuns: signal([]),
          activeAgentCount: signal(occupiedSlots),
          agentActivityForIssue: () => null,
          agentActivityForRun: () => null,
        },
      },
      { provide: SettingsService, useValue: { settings: signal(null) } },
      {
        provide: DispatchService,
        useValue: {
          isDispatchPaused: signal(false),
          usageLimitResetsAt: signal(null),
          pausedHosts: signal([]),
        },
      },
      {
        provide: IssueService,
        useValue: {
          issues: signal([]),
          liveIssueCount: signal(0),
          fetchIssueNumber: () => undefined,
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(StartedGroupComponent);
  fixture.componentRef.setInput('items', items);
  fixture.componentRef.setInput('now', Date.parse('2026-01-01T00:23:00Z'));
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('started group layout', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  it('keeps four Started rows within 200px at 1366px wide', async () => {
    // Arrange
    await page.viewport(1366, 800);

    // Act
    const el = render([1, 2, 3, 4].map((n) => started(n, true)), 4);

    // Assert
    const rows = el.querySelector<HTMLElement>('ul.started-group__rows')!;
    expect(rows.querySelectorAll('fd-board-row')).toHaveLength(4);
    expect(rows.getBoundingClientRect().height).toBeLessThanOrEqual(200);
  });

  it('fills as many row pips as slots are occupied, and rules and tints only those rows', async () => {
    // Arrange
    await page.viewport(1366, 800);

    // Act
    const el = render([started(1, true), started(2, false), started(3, true), started(4, false)], 2);

    // Assert
    const rowPips = el.querySelectorAll('.started-group__rows .slot-pip--filled');
    const headingPips = el.querySelectorAll('.started-group__pips .slot-pip--filled');
    expect(rowPips).toHaveLength(2);
    expect(headingPips).toHaveLength(2);
    const rows = [...el.querySelectorAll<HTMLElement>('.started-group__rows .board-row')];
    const ruled = rows.map((row) => getComputedStyle(row).borderInlineStartColor);
    expect(ruled[0]).not.toBe(ruled[1]);
    expect(ruled[0]).toBe(ruled[2]);
    expect(ruled[1]).toBe(ruled[3]);
    expect(getComputedStyle(rows[1]).backgroundColor).toBe('rgba(0, 0, 0, 0)');
    expect(getComputedStyle(rows[0]).backgroundColor).not.toBe('rgba(0, 0, 0, 0)');
  });
});
