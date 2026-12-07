import { AgentActivity, agentActivitySummary, isPreparing } from './agent-activity.model';

function buildActivity(overrides: Partial<AgentActivity> = {}): AgentActivity {
  return {
    workerRunId: 'run-1',
    issueId: 'issue-1',
    role: 'implement',
    createdAt: '2026-01-01T00:00:00Z',
    lastEventAt: null,
    tasks: [],
    currentTask: null,
    completedTaskCount: 0,
    subagents: [],
    inFlightTool: null,
    tokens: { inputTokens: 0, outputTokens: 0 },
    backgroundTasks: [],
    ...overrides,
  };
}

const tasks = Array.from({ length: 7 }, (_, i) => ({
  id: String(i + 1),
  subject: `Task ${i + 1}`,
  activeForm: null,
  status: i < 3 ? 'completed' : 'pending',
}));

describe('agentActivitySummary', () => {
  it('should render subagent type, current task activeForm and task progress', () => {
    // Arrange
    const activity = buildActivity({
      tasks,
      completedTaskCount: 3,
      currentTask: { id: '4', subject: 'Run tests', activeForm: 'Running tests', status: 'in_progress' },
      subagents: [{ subagentType: 'developer', description: 'Implement', lastTool: 'Bash', lastToolTarget: null }],
    });

    // Act / Assert
    expect(agentActivitySummary(activity)).toBe('developer · Running tests (3/7)');
  });

  it('should label the main agent when no subagent is active', () => {
    // Arrange
    const activity = buildActivity({
      tasks,
      completedTaskCount: 3,
      currentTask: { id: '4', subject: 'Run tests', activeForm: null, status: 'in_progress' },
    });

    // Act / Assert
    expect(agentActivitySummary(activity)).toBe('main agent · Run tests (3/7)');
  });

  it('should use the latest subagent when several are active', () => {
    // Arrange
    const activity = buildActivity({
      subagents: [
        { subagentType: 'developer', description: null, lastTool: null, lastToolTarget: null },
        { subagentType: 'Explore', description: null, lastTool: null, lastToolTarget: null },
      ],
    });

    // Act / Assert
    expect(agentActivitySummary(activity)).toBe('Explore');
  });

  it('should show the in-flight tool when there is no task list', () => {
    // Arrange
    const activity = buildActivity({
      subagents: [{ subagentType: 'developer', description: null, lastTool: null, lastToolTarget: null }],
      inFlightTool: { name: 'Bash', target: null },
    });

    // Act / Assert
    expect(agentActivitySummary(activity)).toBe('developer · Bash');
  });

  it('should show the in-flight tool and its target when the main agent keeps no task list', () => {
    // Arrange
    const activity = buildActivity({ inFlightTool: { name: 'Grep', target: 'screenshot' } });

    // Act / Assert
    expect(agentActivitySummary(activity)).toBe('main agent · Grep screenshot');
  });

  it('should show the subagent last tool and its target when no tool is in flight', () => {
    // Arrange
    const activity = buildActivity({
      subagents: [{ subagentType: 'Explore', description: null, lastTool: 'Read', lastToolTarget: '/workspace/a.ts' }],
    });

    // Act / Assert
    expect(agentActivitySummary(activity)).toBe('Explore · Read /workspace/a.ts');
  });

  it('should take the target from the in-flight tool, not the subagent last tool', () => {
    // Arrange
    const activity = buildActivity({
      subagents: [{ subagentType: 'Explore', description: null, lastTool: 'Read', lastToolTarget: '/workspace/a.ts' }],
      inFlightTool: { name: 'WebFetch', target: null },
    });

    // Act / Assert
    expect(agentActivitySummary(activity)).toBe('Explore · WebFetch');
  });

  it('should keep the current task over the tool target when a task is in progress', () => {
    // Arrange
    const activity = buildActivity({
      tasks,
      completedTaskCount: 3,
      currentTask: { id: '4', subject: 'Run tests', activeForm: 'Running tests', status: 'in_progress' },
      inFlightTool: { name: 'Bash', target: 'dotnet test' },
    });

    // Act / Assert
    expect(agentActivitySummary(activity)).toBe('main agent · Running tests (3/7)');
  });

  it('should show progress with the in-flight tool and target when no task is in progress', () => {
    // Arrange
    const activity = buildActivity({
      tasks,
      completedTaskCount: 3,
      inFlightTool: { name: 'Read', target: '/workspace/a.ts' },
    });

    // Act / Assert
    expect(agentActivitySummary(activity)).toBe('main agent · Read /workspace/a.ts (3/7)');
  });

  it('should show progress with the in-flight tool when no task is in progress', () => {
    // Arrange
    const activity = buildActivity({
      tasks,
      completedTaskCount: 3,
      inFlightTool: { name: 'Read', target: null },
    });

    // Act / Assert
    expect(agentActivitySummary(activity)).toBe('main agent · Read (3/7)');
  });
});

describe('isPreparing', () => {
  it('is true for a run published from its claim that has logged no event', () => {
    // Act / Assert
    expect(isPreparing(buildActivity())).toBe(true);
  });

  it('is false once the run has logged an event', () => {
    // Act / Assert
    expect(isPreparing(buildActivity({ lastEventAt: '2026-01-01T00:00:05Z' }))).toBe(false);
  });

  it('is false for a run with a task list, even without an event time', () => {
    // Act / Assert
    expect(isPreparing(buildActivity({ tasks }))).toBe(false);
  });

  it('is false for a run with an active subagent, even without an event time', () => {
    // Act / Assert
    expect(isPreparing(buildActivity({ subagents: [{ subagentType: 'developer', description: null, lastTool: null, lastToolTarget: null }] }))).toBe(false);
  });

  it('is false for a run with an in-flight tool, even without an event time', () => {
    // Act / Assert
    expect(isPreparing(buildActivity({ inFlightTool: { name: 'Bash', target: null } }))).toBe(false);
  });
});
