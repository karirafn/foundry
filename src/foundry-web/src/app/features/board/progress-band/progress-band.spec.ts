import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { AgentActivity } from '../../../core/models/agent-activity.model';
import { DispatchCapacityService } from '../../../core/services/dispatch-capacity.service';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { IssueService } from '../../issues/issue.service';
import { AuditView, BoardStateService } from '../board-state.service';
import { AuditProgressItem } from '../board.model';
import { ProgressBandComponent } from './progress-band';

const CLAIMED_AT = '2026-01-01T00:00:00Z';
const NOW = Date.parse(CLAIMED_AT) + 47_000;

/** A post-mortem published from its claim that has logged no agent event yet. */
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

const CLAIMED_AUDIT: AuditView<AuditProgressItem> = {
  band: 'workers',
  workerRunId: 'run-audit',
  claimedAt: CLAIMED_AT,
  moved: false,
};

function auditActivity(): AgentActivity {
  return {
    ...preparingPostmortem(),
    workerRunId: 'run-audit',
    issueId: null,
    role: 'retrospective',
    lastEventAt: '2026-01-01T00:00:40Z',
  };
}

function setup(
  roleRuns: readonly AgentActivity[],
  audit: AuditView<AuditProgressItem> | null = null,
): HTMLElement {
  TestBed.configureTestingModule({
    imports: [ProgressBandComponent],
    providers: [
      provideRouter([]),
      {
        provide: DispatchCapacityService,
        useValue: { capacity: signal(null), loadError: signal(null), load: () => Promise.resolve('loaded') },
      },
      {
        provide: WorkerSignalRService,
        useValue: {
          roleRuns: signal(roleRuns),
          activeAgentCount: signal(roleRuns.length),
          agentActivityForRun: (id: string) => roleRuns.find((a) => a.workerRunId === id) ?? null,
        },
      },
      {
        provide: IssueService,
        useValue: { issues: signal([]), liveIssueCount: signal(0), fetchIssueNumber: () => of(123) },
      },
      { provide: BoardStateService, useValue: { tasksExpanded: () => false, toggleTasks: () => undefined } },
    ],
  });
  const fixture = TestBed.createComponent(ProgressBandComponent);
  fixture.componentRef.setInput('workers', []);
  fixture.componentRef.setInput('steps', []);
  fixture.componentRef.setInput('audit', audit);
  fixture.componentRef.setInput('now', NOW);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

describe('ProgressBandComponent', () => {
  it('shows a preparing row for a post-mortem that has logged no event yet', () => {
    // Act
    const el = setup([preparingPostmortem()]);

    // Assert
    const rows = el.querySelectorAll('fd-role-run-row');
    expect(rows).toHaveLength(1);
    expect(rows[0].querySelector('button')?.textContent?.trim()).toBe('Post-mortem #123');
    expect(rows[0].querySelector('.role-run-row__status')?.textContent?.trim()).toBe('Preparing · 47s');
  });

  it('shows a claimed audit as one Preparing row before its Agent Activity arrives', () => {
    // Act
    const el = setup([], CLAIMED_AUDIT);

    // Assert
    const rows = el.querySelectorAll('fd-role-run-row');
    expect(rows).toHaveLength(1);
    expect(rows[0].querySelector('button')?.textContent?.trim()).toBe('Audit');
    expect(rows[0].querySelector('.role-run-row__summary')?.textContent?.trim()).toBe('Preparing · 47s');
  });

  it('keeps a claimed audit to one row once its Agent Activity arrives', () => {
    // Act
    const el = setup([auditActivity()], CLAIMED_AUDIT);

    // Assert
    const rows = el.querySelectorAll('fd-role-run-row');
    expect(rows).toHaveLength(1);
    expect(rows[0].querySelector('.role-run-row__summary')?.textContent?.trim()).toBe('main agent');
  });

  it('fades the audit row in when it changed band without a glide', () => {
    // Act
    const el = setup([], { ...CLAIMED_AUDIT, moved: true });

    // Assert
    expect(el.querySelector('fd-role-run-row .fd-board-moved')).not.toBeNull();
  });
});
