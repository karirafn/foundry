import { AgentActivity } from '../../../../core/models/agent-activity.model';
import { roleRunAccessibleName, roleRunLabel, toRoleRunItem } from './role-run.model';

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
    expect(toRoleRunItem(activity({}))).toEqual({ workerRunId: 'run-1', role: 'postmortem', issueId: 'issue-1' });
  });

  it('makes an audit item with no issue', () => {
    expect(toRoleRunItem(activity({ role: 'retrospective', issueId: null }))).toEqual({
      workerRunId: 'run-1',
      role: 'retrospective',
      issueId: null,
    });
  });

  it('makes no item for a run of another role', () => {
    expect(toRoleRunItem(activity({ role: 'implement' }))).toBeNull();
  });

  it('labels a post-mortem with its issue number', () => {
    const item = toRoleRunItem(activity({}))!;
    expect(roleRunLabel(item, 123)).toBe('Post-mortem #123');
    expect(roleRunAccessibleName(item, 123)).toBe('Post-mortem #123, open issue');
  });

  it('labels a post-mortem whose number has not loaded with an ellipsis', () => {
    expect(roleRunLabel(toRoleRunItem(activity({}))!, null)).toBe('Post-mortem #…');
  });

  it('labels an audit as Audit that opens Suggestions', () => {
    const item = toRoleRunItem(activity({ role: 'retrospective', issueId: null }))!;
    expect(roleRunLabel(item, null)).toBe('Audit');
    expect(roleRunAccessibleName(item, null)).toBe('Audit, open Suggestions');
  });
});
