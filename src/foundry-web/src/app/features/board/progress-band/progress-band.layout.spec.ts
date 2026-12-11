import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { page } from 'vitest/browser';
import { DispatchCapacityService } from '../../../core/services/dispatch-capacity.service';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { IssueService } from '../../issues/issue.service';
import { IssueSummary } from '../../issues/issue.model';
import { LifecycleStep } from '../../issues/lifecycle.model';
import { ItemView } from '../board-state.service';
import { WorkerItem } from '../board.model';
import { ProgressBandComponent } from './progress-band';

const STEPS: readonly LifecycleStep[] = [
  { step: 'detected', actor: 'code', status: 'done', phase: null },
  { step: 'triage', actor: 'claude', status: 'done', phase: null },
  { step: 'implement', actor: 'claude', status: 'current', phase: 'running' },
  { step: 'publish', actor: 'code', status: 'upcoming', phase: null },
];

function worker(n: number): ItemView<WorkerItem> {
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
    round: 2,
    lifecycle: STEPS,
  };
  return {
    band: 'workers',
    issue,
    stage: 'implement',
    runKind: 'fresh',
    phase: 'live',
    moved: false,
    arrived: false,
  };
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('progress band layout', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  it('keeps four In progress rows within 200px at 1366px wide', async () => {
    // Arrange
    await page.viewport(1366, 800);
    TestBed.configureTestingModule({
      providers: [
        {
          provide: DispatchCapacityService,
          useValue: {
            capacity: signal(null),
            loadError: signal(null),
            load: () => Promise.resolve('loaded'),
          },
        },
        {
          provide: WorkerSignalRService,
          useValue: {
            roleRuns: signal([]),
            activeAgentCount: signal(4),
            agentActivityForIssue: () => null,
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
    const fixture = TestBed.createComponent(ProgressBandComponent);
    fixture.componentRef.setInput('workers', [1, 2, 3, 4].map(worker));
    fixture.componentRef.setInput('steps', []);
    fixture.componentRef.setInput('now', Date.parse('2026-01-01T00:23:00Z'));

    // Act
    fixture.detectChanges();

    // Assert
    const rows = (fixture.nativeElement as HTMLElement).querySelector<HTMLElement>(
      'ul.progress-band__rows',
    )!;
    expect(rows.querySelectorAll('fd-board-row')).toHaveLength(4);
    expect(rows.getBoundingClientRect().height).toBeLessThanOrEqual(200);
  });
});
