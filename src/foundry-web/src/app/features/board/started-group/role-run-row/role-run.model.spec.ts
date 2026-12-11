import { AgentActivity } from '../../../../core/models/agent-activity.model';
import { roleRunAccessibleName, roleRunItems, roleRunLabel, toRoleRunItem } from './role-run.model';

function activity(overrides: Partial<AgentActivity>): AgentActivity {
  return {
    workerRunId: 'run-1',
    issueId: 'issue-1',
    role: 'postmortem',
    createdAt: '2026-01-01T00:00:00Z',
    lastEventAt: null,
    tasks: [],
    currentTask: null,
    completedTaskCount: 0,
    subagents: [],
    inFlightTool: null,
    tokens: { inputTokens: 0, outputTokens: null },
    backgroundTasks: [],
    ...overrides,
  };
}

describe('role run model', () => {
  it('makes a post-mortem item that keeps its issue', () => {
    expect(toRoleRunItem(activity({}))).toEqual({
      workerRunId: 'run-1',
      role: 'postmortem',
      issueId: 'issue-1',
    });
  });

  it.each(['retrospective', 'implement'] as const)('makes no item for a run of role %s', (role) => {
    expect(toRoleRunItem(activity({ role, issueId: null }))).toBeNull();
  });

  it('labels a post-mortem with its issue number', () => {
    expect(roleRunLabel(123)).toBe('Post-mortem #123');
    expect(roleRunAccessibleName(123)).toBe('Post-mortem #123, open issue');
  });

  it('labels a post-mortem whose number has not loaded with an ellipsis', () => {
    expect(roleRunLabel(null)).toBe('Post-mortem #…');
  });

  it('lists only the post-mortem runs', () => {
    // Act
    const items = roleRunItems([activity({}), activity({ workerRunId: 'run-audit', role: 'retrospective', issueId: null })]);

    // Assert
    expect(items.map((i) => i.workerRunId)).toEqual(['run-1']);
  });
});
