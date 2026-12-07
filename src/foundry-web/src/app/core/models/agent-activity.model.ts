/** Minutes without an agent event before a run is styled as silent. */
export const AGENT_SILENCE_THRESHOLD_MINUTES = 5;

/** An entry in the agent's own task list (TaskCreate / TaskUpdate). */
export interface AgentTaskItem {
  readonly id: string;
  readonly subject: string;
  readonly activeForm: string | null;
  readonly status: string;
}

/** A subagent that has been spawned and has not yet reported completion. */
export interface ActiveSubagent {
  readonly subagentType: string;
  readonly description: string | null;
  readonly lastTool: string | null;
  /** The redacted target of `lastTool`; null when it has none or came from a progress event. */
  readonly lastToolTarget: string | null;
}

/** The most recent tool call with no matching tool result yet. */
export interface InFlightTool {
  readonly name: string;
  /** What the tool acts on (a path, a search pattern or a command), redacted and truncated; null when unmapped. */
  readonly target: string | null;
}

/** A background task the agent started and is still running, e.g. a backgrounded shell command. */
export interface BackgroundTask {
  /** The CLI's task type, e.g. "local_bash"; never shown. */
  readonly taskType: string;
  /** The redacted, collapsed description, usually the shell command; may be empty. */
  readonly description: string;
}

/** Billable token totals; the server computes them, the client never sums token buckets. */
export interface AgentTokenTotals {
  /** Billable input (uncached + cache read + cache write) so far. */
  readonly inputTokens: number;
  /** Final output; null until the run's result event reports it. */
  readonly outputTokens: number | null;
}

/**
 * Live Agent Activity projection for a run that holds a worker slot, pushed over the worker hub. A run is sent from
 * its claim with an empty projection: `lastEventAt` stays null, with no tasks, subagents or in-flight tool, until
 * the agent logs its first event.
 */
export interface AgentActivity {
  readonly workerRunId: string;
  /** Null for a run with no issue, such as an audit. */
  readonly issueId: string | null;
  /** The run's Worker Role name; null on older payloads that predate the field. */
  readonly role: string | null;
  /** When the run was claimed (took its slot); the start of a run that has logged nothing yet. */
  readonly createdAt: string;
  readonly lastEventAt: string | null;
  readonly tasks: readonly AgentTaskItem[];
  readonly currentTask: AgentTaskItem | null;
  readonly completedTaskCount: number;
  readonly subagents: readonly ActiveSubagent[];
  readonly inFlightTool: InFlightTool | null;
  readonly tokens: AgentTokenTotals;
  /** The full live set of background tasks; kept after the agent's turn ends. */
  readonly backgroundTasks: readonly BackgroundTask[];
}

/** Sent when a run gives up its slot (leaves starting and active) and its projection is disposed. */
export interface AgentActivityEnded {
  readonly workerRunId: string;
  readonly issueId: string | null;
}

/**
 * One-line summary for an issue card, e.g. "developer · Running tests (3/7)":
 * the latest active subagent type (or main agent), the current task and task progress.
 * Without a task list it falls back to the in-flight tool and its target, e.g. "main agent · Grep screenshot".
 */
export function agentActivitySummary(activity: AgentActivity): string {
  const subagent = activity.subagents.length > 0 ? activity.subagents[activity.subagents.length - 1] : null;
  const agent = subagent?.subagentType ?? 'main agent';
  const total = activity.tasks.length;
  const progress = total > 0 ? `(${activity.completedTaskCount}/${total})` : null;
  const task = activity.currentTask;
  const step = task !== null ? (task.activeForm ?? task.subject) : null;
  const tool = activity.inFlightTool !== null
    ? toolText(activity.inFlightTool.name, activity.inFlightTool.target)
    : subagent?.lastTool
      ? toolText(subagent.lastTool, subagent.lastToolTarget)
      : null;

  const detail = step !== null
    ? [step, progress].filter((p) => p !== null).join(' ')
    : [tool, progress].filter((p) => p !== null).join(' ');

  return detail.length > 0 ? `${agent} · ${detail}` : agent;
}

/**
 * Whether the run has not logged an agent event yet: it is published from its claim with an empty projection while
 * its container and session start. Consumers read it as no activity, except a role-run row, which shows "Preparing".
 */
export function isPreparing(activity: AgentActivity): boolean {
  return activity.lastEventAt === null
    && activity.tasks.length === 0
    && activity.subagents.length === 0
    && activity.inFlightTool === null;
}

/** A tool and what it acts on, e.g. "Grep screenshot"; the name alone when it has no target. */
export function toolText(name: string, target: string | null): string {
  return target ? `${name} ${target}` : name;
}
