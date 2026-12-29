import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { AgentActivity } from '../../../core/models/agent-activity.model';
import { DispatchCapacityService } from '../../../core/services/dispatch-capacity.service';
import { DispatchService } from '../../../core/services/dispatch.service';
import { SettingsService } from '../../../core/services/settings.service';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { IssueSummary } from '../../issues/issue.model';
import { IssueService } from '../../issues/issue.service';
import { LifecycleStep } from '../../issues/lifecycle.model';
import { AuditView, ItemView } from '../board-state.service';
import { AuditStartedItem, StartedItem } from '../board.model';
import { StartedGroupComponent } from './started-group';

const CLAIMED_AT = '2026-01-01T00:00:00Z';
const NOW = Date.parse(CLAIMED_AT) + 47_000;

const STEPS: readonly LifecycleStep[] = [
  { step: 'triage', actor: 'claude', status: 'done', phase: null },
  { step: 'review_queued', actor: 'code', status: 'current', phase: null },
];

function preparingPostmortem(): AgentActivity {
  return {
    workerRunId: 'run-pm',
    issueId: 'issue-1',
    role: 'postmortem',
    createdAt: CLAIMED_AT,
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

const CLAIMED_AUDIT: AuditView<AuditStartedItem> = {
  band: 'started',
  workerRunId: 'run-audit',
  claimedAt: CLAIMED_AT,
  moved: false,
};

function started(n: number, holdsSlot: boolean): ItemView<StartedItem> {
  const issue: IssueSummary = {
    id: `s${n}`,
    issueNumber: 1000 + n,
    title: `Started ${n}`,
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
    enteredStateAt: CLAIMED_AT,
    round: 1,
    startedAt: CLAIMED_AT,
    holdsSlot,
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

let liveActivity: AgentActivity | null = null;
let lastFixture: ComponentFixture<StartedGroupComponent>;

function setup(
  items: readonly ItemView<StartedItem>[],
  roleRuns: readonly AgentActivity[] = [],
  audit: AuditView<AuditStartedItem> | null = null,
  occupiedSlots = 0,
  issueActivity: AgentActivity | null = null,
  now: number = NOW,
): HTMLElement {
  liveActivity = issueActivity;
  TestBed.configureTestingModule({
    imports: [StartedGroupComponent],
    providers: [
      provideRouter([]),
      {
        provide: DispatchCapacityService,
        useValue: {
          capacity: signal({ maxConcurrent: 3, occupiedSlots }),
          loadError: signal(null),
          load: () => Promise.resolve('loaded'),
        },
      },
      {
        provide: WorkerSignalRService,
        useValue: {
          roleRuns: signal(roleRuns),
          activeAgentCount: signal(roleRuns.length),
          agentActivityForRun: (id: string) => roleRuns.find((a) => a.workerRunId === id) ?? null,
          agentActivityForIssue: () => liveActivity,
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
          fetchIssueNumber: () => of(123),
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(StartedGroupComponent);
  lastFixture = fixture;
  fixture.componentRef.setInput('items', items);
  fixture.componentRef.setInput('audit', audit);
  fixture.componentRef.setInput('now', now);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

describe('StartedGroupComponent', () => {
  describe('a completed issue awaiting its post-mortem', () => {
    function awaiting(steps: readonly LifecycleStep[]): ItemView<StartedItem> {
      const base = started(1, false);
      return {
        ...base,
        stage: null,
        runKind: null,
        issue: {
          ...base.issue,
          state: 'completed',
          stage: 'done',
          awaitsPostmortem: true,
          lifecycle: steps,
        },
      };
    }
    const QUEUED: readonly LifecycleStep[] = [
      { step: 'done', actor: 'code', status: 'done', phase: null },
      { step: 'postmortem_queued', actor: 'code', status: 'current', phase: null },
      { step: 'postmortem', actor: 'claude', status: 'upcoming', phase: null },
    ];
    const RUNNING: readonly LifecycleStep[] = [
      { step: 'done', actor: 'code', status: 'done', phase: null },
      { step: 'postmortem_queued', actor: 'code', status: 'done', phase: null },
      { step: 'postmortem', actor: 'claude', status: 'current', phase: 'running' },
    ];

    it('shows the post-mortem tag and the wait reason while queued', () => {
      // Act
      const el = setup([awaiting(QUEUED)]);

      // Assert
      expect(el.querySelector('.started-group__tag')?.textContent).toContain('post-mortem');
      expect(el.querySelector('fd-run-kind-tag')).toBeNull();
      expect(el.querySelector('.board-row__marker')?.textContent?.trim()).toMatch(/^Waiting/);
    });

    it('shows the running marker with elapsed time from the live post-mortem run', () => {
      // Act
      const el = setup([awaiting(RUNNING)], [{ ...preparingPostmortem(), issueId: 's1' }]);

      // Assert
      expect(el.querySelector('.board-row__marker')?.textContent?.trim()).toBe(
        'Running the post-mortem · 47s',
      );
    });
  });

  it('shows a claimed audit as one audit row marked Preparing source before any Agent Activity', () => {
    // Act
    const el = setup([], [], CLAIMED_AUDIT);

    // Assert
    const rows = el.querySelectorAll('fd-audit-row');
    expect(rows).toHaveLength(1);
    expect(rows[0].querySelector('.board-row__title')?.textContent?.trim()).toBe('Audit');
    expect(rows[0].querySelector('.board-row__marker')?.textContent?.trim()).toBe(
      'Preparing source · 47s',
    );
  });

  it('places the audit row after the issue rows and names it for the glide', () => {
    // Act
    const el = setup([started(1, true)], [], CLAIMED_AUDIT);

    // Assert
    const rows = [...el.querySelectorAll('.started-group__rows > li > *')].map((n) => n.localName);
    expect(rows).toEqual(['fd-board-row', 'fd-audit-row']);
    expect(el.querySelector('fd-audit-row fd-board-row')?.getAttribute('style')).toContain(
      'fd-card-audit',
    );
  });

  it('opens Suggestions when the audit row is pressed', () => {
    // Arrange
    const el = setup([], [], CLAIMED_AUDIT);
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    const button = el.querySelector<HTMLButtonElement>('fd-audit-row button')!;

    // Act
    button.click();

    // Assert
    expect(navigate).toHaveBeenCalledWith('/suggestions');
    expect(button.getAttribute('aria-label')).toBe('Audit, open Suggestions');
  });

  it('fills the pip, and only the pip, of a row that holds a slot, with the working rule', () => {
    // Act
    const el = setup([started(1, true), started(2, false)]);

    // Assert
    const items = el.querySelectorAll<HTMLElement>('.started-group__rows > li');
    expect(items[0].dataset['tone']).toBe('working');
    expect(items[0].querySelectorAll('fd-slot-pip .slot-pip--filled')).toHaveLength(1);
    expect(items[1].dataset['tone']).toBeUndefined();
    expect(items[1].querySelectorAll('fd-slot-pip .slot-pip--filled')).toHaveLength(0);
    expect(items[1].querySelectorAll('fd-slot-pip .slot-pip')).toHaveLength(1);
  });

  it('shows as many filled row pips as the heading shows slots in use', () => {
    // Act
    const el = setup([started(1, true), started(2, true), started(3, false)], [], null, 2);

    // Assert
    const rowPips = el.querySelectorAll('.started-group__rows fd-slot-pip .slot-pip--filled');
    const headingPips = el.querySelectorAll('.started-group__pips .slot-pip--filled');
    expect(rowPips).toHaveLength(2);
    expect(headingPips).toHaveLength(2);
    expect(el.querySelector('.started-group__slots')?.textContent).toContain('2 of 3 slots');
  });

  it('marks a row with the current step and its time in the state', () => {
    // Act
    const el = setup([started(1, false)]);

    // Assert
    expect(el.querySelector('.board-row__marker')?.textContent?.trim()).toBe(
      'Queued for review · 47s',
    );
  });

  it('marks a blocked started row with its blockers', () => {
    // Arrange
    const blocked = started(1, false);
    const item = {
      ...blocked,
      issue: { ...blocked.issue, waitsOnBlockers: true, blockedBy: [1618, 1619] },
    };

    // Act
    const el = setup([item]);

    // Assert
    expect(el.querySelector('.board-row__marker')?.textContent?.trim()).toBe('Blocked by #1618 +1');
  });

  it('fades the audit row in when it changed group without a glide', () => {
    // Act
    const el = setup([], [], { ...CLAIMED_AUDIT, moved: true });

    // Assert
    expect(el.querySelector('fd-audit-row .fd-board-moved')).not.toBeNull();
  });

  describe('a row that holds a slot', () => {
    const EVENT_AT = Date.parse(CLAIMED_AT);
    const SILENT_NOW = EVENT_AT + 11 * 60_000;
    const CLAUDE_STEPS: readonly LifecycleStep[] = [
      { step: 'implement', actor: 'claude', status: 'current', phase: 'running' },
    ];

    function active(overrides: Partial<AgentActivity>): AgentActivity {
      return {
        ...preparingPostmortem(),
        issueId: 's1',
        role: 'implement',
        lastEventAt: CLAIMED_AT,
        inFlightTool: { name: 'Bash', target: null },
        ...overrides,
      };
    }

    function claudeRow(): ItemView<StartedItem> {
      const base = started(1, true);
      return { ...base, issue: { ...base.issue, lifecycle: CLAUDE_STEPS } };
    }

    function markerOf(el: HTMLElement): HTMLElement {
      return el.querySelector<HTMLElement>('.board-row__marker > *, .board-row__marker')!;
    }

    it('names the silence in the marker, with the normal marker in the title, and warns the rule', () => {
      // Act
      const el = setup([claudeRow()], [], null, 0, active({}), SILENT_NOW);

      // Assert
      const marker = el.querySelector<HTMLElement>('.started-group__marker--silent')!;
      expect(marker.textContent?.trim()).toBe('silent 11m · Bash running');
      expect(marker.title).toMatch(/^silent 11m · Bash running · .+/);
      expect(marker.title).not.toBe(marker.textContent?.trim());
      expect(el.querySelector<HTMLElement>('.started-group__rows > li')?.dataset['tone']).toBe('warning');
    });

    it('keeps the normal marker while the run waits on background tasks', () => {
      // Act
      const el = setup(
        [claudeRow()],
        [],
        null,
        0,
        active({ backgroundTasks: [{ taskType: 'local_bash', description: 'sleep 900' }] }),
        SILENT_NOW,
      );

      // Assert
      expect(el.querySelector('.started-group__marker--silent')).toBeNull();
      expect(markerOf(el).textContent).not.toContain('silent');
    });

    it('keeps the normal marker when the last event is recent', () => {
      // Act
      const el = setup([claudeRow()], [], null, 0, active({}), EVENT_AT + 30_000);

      // Assert
      expect(el.querySelector('.started-group__marker--silent')).toBeNull();
      expect(el.querySelector<HTMLElement>('.started-group__rows > li')?.dataset['tone']).toBe('working');
    });

    it('keeps the normal marker when there is no activity yet', () => {
      // Act
      const el = setup([claudeRow()], [], null, 0, null, SILENT_NOW);

      // Assert
      expect(el.querySelector('.started-group__marker--silent')).toBeNull();
    });

    it('keeps the marker of a step that is Foundry\'s own code', () => {
      // Act
      const el = setup([started(1, true)], [], null, 0, active({}), SILENT_NOW);

      // Assert
      expect(el.querySelector('.started-group__marker--silent')).toBeNull();
      expect(markerOf(el).textContent?.trim()).toMatch(/^Queued for review/);
    });

    it('returns to the normal marker once the run emits an event', () => {
      // Arrange
      const el = setup([claudeRow()], [], null, 0, active({}), SILENT_NOW);
      expect(el.querySelector('.started-group__marker--silent')).not.toBeNull();

      // Act
      liveActivity = active({ lastEventAt: new Date(SILENT_NOW + 1_000).toISOString() });
      lastFixture.componentRef.setInput('now', SILENT_NOW + 2_000);
      lastFixture.detectChanges();

      // Assert
      expect(el.querySelector('.started-group__marker--silent')).toBeNull();
      expect(el.querySelector<HTMLElement>('.started-group__rows > li')?.dataset['tone']).toBe('working');
    });
  });
});
