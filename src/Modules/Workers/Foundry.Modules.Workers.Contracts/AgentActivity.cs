namespace Foundry.Modules.Workers.Contracts;

/// <summary>
/// Live, in-memory projection of a running worker's stream-json events, broadcast to the
/// dashboard as the run progresses. Presentation-only: never persisted, rebuilt from the
/// container log after a restart. Text fields are summaries, never tool result bodies.
/// <c>Role</c> is the Worker Role the run was dispatched with; <c>IssueId</c> is null for a run with no issue, such as a retrospective. <c>BackgroundTasks</c> is the
/// CLI's full live set of background tasks; it outlives the turn that started them.
/// A run has a snapshot from its claim (<c>StartingRun</c>): <c>CreatedAt</c> is that claim time, and
/// <c>LastEventAt</c> stays null, with an empty projection, until the run logs its first stream-json event.
/// </summary>
public sealed record AgentActivity(
    WorkerRunId WorkerRunId,
    Guid? IssueId,
    string Role,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastEventAt,
    IReadOnlyList<AgentTaskItem> Tasks,
    AgentTaskItem? CurrentTask,
    int CompletedTaskCount,
    IReadOnlyList<ActiveSubagent> Subagents,
    InFlightTool? InFlightTool,
    AgentTokenTotals Tokens,
    IReadOnlyList<BackgroundTask> BackgroundTasks);

/// <summary>An entry in the agent's own task list (<c>TaskCreate</c> / <c>TaskUpdate</c>).</summary>
public sealed record AgentTaskItem(
    string Id,
    string Subject,
    string? ActiveForm,
    string Status);

/// <summary>A subagent that has been spawned and has not yet reported completion.</summary>
/// <param name="LastToolTarget">
/// The target of <c>LastTool</c>, as <see cref="InFlightTool.Target"/>; null when <c>LastTool</c>
/// came from a progress event, which names the tool only.
/// </param>
public sealed record ActiveSubagent(
    string SubagentType,
    string? Description,
    string? LastTool,
    string? LastToolTarget);

/// <summary>The most recent tool call with no matching tool result yet.</summary>
/// <param name="Target">
/// What the tool acts on, redacted and truncated: the file path of <c>Read</c>, <c>Edit</c> and
/// <c>Write</c>, the pattern of <c>Grep</c> and <c>Glob</c>, the command of <c>Bash</c>; null for any other tool.
/// </param>
public sealed record InFlightTool(
    string Name,
    string? Target);

/// <summary>Billable token totals for the run so far.</summary>
/// <param name="InputTokens">
/// Billable input tokens (uncached + cache-read + cache-write) summed across streamed assistant
/// messages, de-duplicated by message id.
/// </param>
/// <param name="OutputTokens">
/// Final output tokens from the <c>result</c> event's <c>modelUsage</c>; <see langword="null"/>
/// until the session completes, because streamed messages only carry a start-of-message stub.
/// </param>
public sealed record AgentTokenTotals(
    long InputTokens,
    long? OutputTokens);

/// <summary>Payload broadcast when a run leaves <c>StartingRun</c> and <c>ActiveRun</c> and its projection is disposed.</summary>
public sealed record AgentActivityEnded(
    WorkerRunId WorkerRunId,
    Guid? IssueId);

/// <summary>
/// A background task the agent started and is still running, e.g. a backgrounded shell command.
/// </summary>
/// <param name="TaskType">The CLI's task type, e.g. <c>local_bash</c>; empty when absent.</param>
/// <param name="Description">The redacted, collapsed task description; empty when absent.</param>
public sealed record BackgroundTask(
    string TaskType,
    string Description);
