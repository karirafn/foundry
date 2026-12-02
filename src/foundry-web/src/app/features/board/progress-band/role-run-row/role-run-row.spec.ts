import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { AgentActivity } from '../../../../core/models/agent-activity.model';
import { WorkerSignalRService } from '../../../../core/services/worker-signalr.service';
import { RoleRunItem } from './role-run.model';
import { RoleRunRowComponent } from './role-run-row';

const POSTMORTEM: RoleRunItem = { workerRunId: 'run-pm', role: 'postmortem', issueId: 'issue-1' };
const AUDIT: RoleRunItem = { workerRunId: 'run-audit', role: 'retrospective', issueId: null };

function activity(): AgentActivity {
  const task = { id: '1', subject: 'Read the packet', activeForm: 'Reading the packet', status: 'in_progress' };
  return {
    workerRunId: 'run-pm',
    issueId: 'issue-1',
    role: 'postmortem',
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

function setup(item: RoleRunItem, issueNumber: number | null = 123) {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    imports: [RoleRunRowComponent],
    providers: [
      provideRouter([]),
      {
        provide: WorkerSignalRService,
        useValue: { agentActivityForRun: (id: string) => (id === 'run-pm' ? activity() : null) },
      },
    ],
  });
  const fixture = TestBed.createComponent(RoleRunRowComponent);
  fixture.componentRef.setInput('item', item);
  fixture.componentRef.setInput('issueNumber', issueNumber);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, el, button: el.querySelector('button')! };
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
    expect(el.querySelector('.role-run-row__status')?.textContent?.trim()).toBe('main agent · Reading the packet (0/1)');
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
});
