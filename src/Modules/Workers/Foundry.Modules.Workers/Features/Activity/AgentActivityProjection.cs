using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.Modules.Workers.Features.Runs;
using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.Modules.Workers.Features.Activity;

/// <summary>
/// Folds a worker's <c>claude --output-format stream-json</c> log into the Agent Activity
/// projection: the agent's task list, active subagents, the in-flight tool, background
/// tasks, token totals and <c>LastEventAt</c>. Workflow-agnostic — it reads the agent's own signals.
/// </summary>
/// <remarks>
/// Stateful: tool calls, task ids and subagents are correlated across lines, so a single
/// instance must see one container log in order. A repeated <c>system/init</c> (the
/// <c>claude -c</c> transient retry) continues the projection rather than resetting it.
/// Not thread-safe.
/// </remarks>
internal sealed partial class AgentActivityProjection
{
    private const int MaxSummaryLength = 200;
    private const int MaxToolTargetLength = 120;
    private const int MaxTrackedEntries = 1_000;
    private const int MaxTrackedMessageIds = 20_000;
    private const int MaxTasks = 200;

    private readonly List<TaskEntry> _tasks = [];
    private readonly Dictionary<string, PendingTool> _pendingTools = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SubagentEntry> _subagents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _subagentKeyByTaskId = new(StringComparer.Ordinal);
    private readonly HashSet<string> _countedMessageIds = new(StringComparer.Ordinal);

    private IReadOnlyList<BackgroundTask> _backgroundTasks = [];

    private long _sequence;
    private long _inputTokens;
    private long _cacheReadInputTokens;
    private long _cacheCreationInputTokens;
    private long? _finalOutputTokens;

    public DateTimeOffset? LastEventAt { get; private set; }

    /// <summary>
    /// Applies one container log line. Returns <see langword="true"/> when the line was a
    /// stream-json event (and so may have changed the projection); non-JSON lines are ignored.
    /// </summary>
    public bool Apply(string line, DateTimeOffset receivedAt)
    {
        (string prefix, string body) = DockerLogLine.Split(line);
        string trimmed = body.Trim();

        if (trimmed.Length == 0 || trimmed[0] != '{')
        {
            return false;
        }

        JsonObject? evt = AgentTranscriptFormatter.TryParseObject(trimmed);

        if (evt is null || ReadString(evt["type"]) is not { } type)
        {
            return false;
        }

        DateTimeOffset at = AgentTranscriptFormatter.ReadTimestamp(evt["timestamp"])
            ?? DockerLogLine.ParseTimestamp(prefix)
            ?? receivedAt;

        if (LastEventAt is null || at > LastEventAt)
        {
            LastEventAt = at;
        }

        switch (type)
        {
            case "assistant":
                ApplyAssistant(evt);
                break;

            case "user":
                ApplyUser(evt);
                break;

            case "system":
                ApplySystem(evt);
                break;

            case "result":
                // The session ended; anything still pending will never resolve. A claude -c
                // retry that follows starts fresh tool calls but keeps tasks and token totals.
                _pendingTools.Clear();
                _subagents.Clear();
                _subagentKeyByTaskId.Clear();
                _finalOutputTokens = ModelUsageReader.Read(evt).OutputTokens;
                break;
        }

        return true;
    }

    public AgentActivity Snapshot(WorkerRunId workerRunId, Guid? issueId, string role, DateTimeOffset createdAt)
    {
        List<AgentTaskItem> tasks = _tasks.Select(t => t.ToItem()).ToList();

        AgentTaskItem? currentTask = _tasks
            .Where(t => t.Status == "in_progress")
            .OrderByDescending(t => t.UpdatedSequence)
            .Select(t => t.ToItem())
            .FirstOrDefault();

        List<ActiveSubagent> subagents = _subagents.Values
            .OrderBy(s => s.Sequence)
            .Select(s => new ActiveSubagent(s.SubagentType, s.Description, s.LastTool, s.LastToolTarget))
            .ToList();

        // Prefer an ordinary tool over the Agent call that is pending for a subagent's whole
        // lifetime: subagents are shown separately, the tool they are running is more useful.
        InFlightTool? inFlightTool = _pendingTools.Values
            .OrderBy(t => AgentTranscriptFormatter.IsAgentTool(t.Name) ? 0 : 1)
            .ThenBy(t => t.Sequence)
            .Select(t => new InFlightTool(t.Name, ToolTarget(t.Name, t.Input)))
            .LastOrDefault();

        return new AgentActivity(
            WorkerRunId: workerRunId,
            IssueId: issueId,
            Role: role,
            CreatedAt: createdAt,
            LastEventAt: LastEventAt,
            Tasks: tasks,
            CurrentTask: currentTask,
            CompletedTaskCount: _tasks.Count(t => t.Status == "completed"),
            Subagents: subagents,
            InFlightTool: inFlightTool,
            Tokens: new AgentTokenTotals(
                new TokenUsage(_inputTokens, _cacheReadInputTokens, _cacheCreationInputTokens, null)
                    .BillableInputTokens ?? 0,
                _finalOutputTokens),
            BackgroundTasks: _backgroundTasks);
    }

    private void ApplyAssistant(JsonObject evt)
    {
        // A claude -c retry continues after a result event: its output is not final any more.
        _finalOutputTokens = null;

        CountUsage(evt["message"]);

        string? parentToolUseId = ReadString(evt["parent_tool_use_id"]);

        foreach (JsonObject block in AgentTranscriptFormatter.ContentBlocks(evt))
        {
            if (ReadString(block["type"]) == "tool_use")
            {
                ApplyToolUse(block, parentToolUseId);
            }
        }
    }

    private void CountUsage(JsonNode? message)
    {
        // Each message is emitted once per content block with identical usage, so count it once.
        // Streamed output_tokens is a start-of-message stub, never the final count, so only the
        // input buckets are summed here; final output comes from the result event.
        if (message?["usage"] is not JsonObject usage
            || ReadString(message["id"]) is not { } messageId)
        {
            return;
        }

        if (_countedMessageIds.Count >= MaxTrackedMessageIds)
        {
            _countedMessageIds.Clear();
        }

        if (!_countedMessageIds.Add(messageId))
        {
            return;
        }

        _inputTokens += ReadLong(usage["input_tokens"]);
        _cacheReadInputTokens += ReadLong(usage["cache_read_input_tokens"]);
        _cacheCreationInputTokens += ReadLong(usage["cache_creation_input_tokens"]);
    }

    private void ApplyToolUse(JsonObject block, string? parentToolUseId)
    {
        string name = ReadString(block["name"]) ?? "tool";
        JsonNode? input = block["input"];
        string? id = ReadString(block["id"]);
        long sequence = ++_sequence;

        if (id is not null)
        {
            Track(_pendingTools, id, new PendingTool(name, sequence, input as JsonObject));
        }

        if (parentToolUseId is not null && _subagents.TryGetValue(parentToolUseId, out SubagentEntry? parent))
        {
            parent.LastTool = name;
            parent.LastToolTarget = ToolTarget(name, input as JsonObject);
        }

        switch (name)
        {
            case "TaskUpdate":
                ApplyTaskUpdate(input, sequence);
                break;

            case "Agent" or "Task" when id is not null:
                Track(_subagents, id, new SubagentEntry(
                    ReadString(input?["subagent_type"]) ?? "subagent",
                    Redact(ReadString(input?["description"])),
                    sequence));
                break;
        }
    }

    private void ApplyUser(JsonObject evt)
    {
        foreach (JsonObject block in AgentTranscriptFormatter.ContentBlocks(evt))
        {
            if (ReadString(block["type"]) != "tool_result"
                || ReadString(block["tool_use_id"]) is not { } toolUseId
                || !_pendingTools.Remove(toolUseId, out PendingTool? pending))
            {
                continue;
            }

            bool isError = block["is_error"]?.GetValueKind() == JsonValueKind.True;

            if (pending.Name == "TaskCreate" && !isError)
            {
                ApplyTaskCreated(pending, ResolveCreatedTaskId(evt, block));
            }

            // Subagents normally leave on their task notification. One that never produced
            // task events (no task id) leaves when its Agent call returns instead.
            if (AgentTranscriptFormatter.IsAgentTool(pending.Name)
                && !_subagentKeyByTaskId.ContainsValue(toolUseId))
            {
                _subagents.Remove(toolUseId);
            }
        }
    }

    private void ApplySystem(JsonObject evt)
    {
        string? taskId = ReadString(evt["task_id"]);

        switch (ReadString(evt["subtype"]))
        {
            case "task_started" when taskId is not null:
                ApplySubagentStarted(evt, taskId);
                break;

            case "task_progress" when taskId is not null:
                if (FindSubagent(taskId) is { } progressing
                    && ReadString(evt["last_tool_name"]) is { } lastTool)
                {
                    progressing.LastTool = lastTool;
                    progressing.LastToolTarget = null;
                }

                break;

            case "task_notification" when taskId is not null:
                string status = ReadString(evt["status"]) ?? "completed";

                if (status is not ("running" or "pending")
                    && _subagentKeyByTaskId.Remove(taskId, out string? key))
                {
                    _subagents.Remove(key);
                }

                break;

            case "background_tasks_changed":
                ApplyBackgroundTasksChanged(evt);
                break;

            // init (also repeated by the claude -c retry), thinking_tokens, hooks and unknown
            // subtypes only advance LastEventAt.
        }
    }

    private void ApplyBackgroundTasksChanged(JsonObject evt)
    {
        // The event carries the full live set, so it replaces the cached one rather than merging.
        // It is kept across a result event: background tasks outlive the turn that started them.
        if (evt["tasks"] is not JsonArray tasks)
        {
            return;
        }

        _backgroundTasks = tasks
            .OfType<JsonObject>()
            .Take(MaxTasks)
            .Select(task => new BackgroundTask(
                ReadString(task["task_type"]) ?? string.Empty,
                Redact(ReadString(task["description"])) ?? string.Empty))
            .ToList();
    }

    private void ApplySubagentStarted(JsonObject evt, string taskId)
    {
        string? toolUseId = ReadString(evt["tool_use_id"]);
        string? subagentType = ReadString(evt["subagent_type"]);
        string? description = Redact(ReadString(evt["description"]));

        if (toolUseId is not null && _subagents.TryGetValue(toolUseId, out SubagentEntry? known))
        {
            known.SubagentType = subagentType ?? known.SubagentType;
            known.Description = description ?? known.Description;
            Track(_subagentKeyByTaskId, taskId, toolUseId);
            return;
        }

        // Tasks also cover background shells; only subagent tasks are tracked here.
        if (subagentType is null)
        {
            return;
        }

        string key = toolUseId ?? $"task:{taskId}";
        Track(_subagents, key, new SubagentEntry(subagentType, description, ++_sequence));
        Track(_subagentKeyByTaskId, taskId, key);
    }

    private SubagentEntry? FindSubagent(string taskId)
    {
        return _subagentKeyByTaskId.TryGetValue(taskId, out string? key)
            && _subagents.TryGetValue(key, out SubagentEntry? subagent)
                ? subagent
                : null;
    }

    private void ApplyTaskCreated(PendingTool pending, string? taskId)
    {
        if (_tasks.Count >= MaxTasks)
        {
            return;
        }

        string id = taskId ?? NextTaskId();
        string subject = Redact(ReadString(pending.Input?["subject"])) ?? $"Task {id}";
        string? activeForm = Redact(ReadString(pending.Input?["activeForm"]));

        _tasks.RemoveAll(t => t.Id == id);
        _tasks.Add(new TaskEntry(id, subject, activeForm, "pending", ++_sequence));
    }

    private void ApplyTaskUpdate(JsonNode? input, long sequence)
    {
        if (ReadId(input?["taskId"]) is not { } id
            || _tasks.Find(t => t.Id == id) is not { } task)
        {
            return;
        }

        string? status = ReadString(input?["status"]);

        if (status == "deleted")
        {
            _tasks.Remove(task);
            return;
        }

        task.Subject = Redact(ReadString(input?["subject"])) ?? task.Subject;
        task.ActiveForm = Redact(ReadString(input?["activeForm"])) ?? task.ActiveForm;

        if (status is not null)
        {
            task.Status = status;
            task.UpdatedSequence = sequence;
        }
    }

    private static string? ResolveCreatedTaskId(JsonObject evt, JsonObject block)
    {
        // Structured result first, then the "Task #N created" text the CLI renders.
        if (ReadId(evt["tool_use_result"]?["task"]?["id"]) is { } structured)
        {
            return structured;
        }

        string? text = AgentTranscriptFormatter.ReadToolResultText(block["content"]);

        if (text is null)
        {
            return null;
        }

        Match match = TaskIdPattern().Match(text);

        return match.Success ? match.Groups["id"].Value : null;
    }

    private string NextTaskId()
    {
        int next = _tasks
            .Select(t => int.TryParse(t.Id, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max() + 1;

        return next.ToString(CultureInfo.InvariantCulture);
    }

    private static string? ReadId(JsonNode? node)
    {
        return ReadString(node)
            ?? (ReadNumber(node) is { } number ? number.ToString(CultureInfo.InvariantCulture) : null);
    }

    private static string? ReadString(JsonNode? node) => AgentTranscriptFormatter.ReadString(node);

    private static decimal? ReadNumber(JsonNode? node) => AgentTranscriptFormatter.ReadNumber(node);

    private static long ReadLong(JsonNode? node)
    {
        return ReadNumber(node) is { } number && number > 0 ? (long)number : 0;
    }

    private static string? Redact(string? text)
    {
        // Source lines are redacted before they arrive; redact again because JSON unescaping
        // can surface a secret shape the escaped form did not match.
        string collapsed = AgentTranscriptFormatter.Collapse(text, MaxSummaryLength);

        return collapsed.Length == 0 ? null : SecretRedactor.Redact(collapsed);
    }

    private static string? ToolTarget(string toolName, JsonObject? input)
    {
        string? field = toolName switch
        {
            "Read" or "Edit" or "Write" => "file_path",
            "Grep" or "Glob" => "pattern",
            "Bash" => "command",
            _ => null,
        };

        if (field is null)
        {
            return null;
        }

        // Redact the whole value before truncating: a cut that drops a quoted secret's closing
        // quote makes SecretRedactor mask only its first word.
        string collapsed = AgentTranscriptFormatter.Collapse(ReadString(input?[field]), int.MaxValue);

        return collapsed.Length == 0
            ? null
            : AgentTranscriptFormatter.Collapse(SecretRedactor.Redact(collapsed), MaxToolTargetLength);
    }

    private static void Track<T>(Dictionary<string, T> map, string key, T value)
    {
        // Bound the correlation state: a run killed mid-tool leaves entries that never resolve.
        if (map.Count >= MaxTrackedEntries && !map.ContainsKey(key))
        {
            map.Clear();
        }

        map[key] = value;
    }

    private sealed record PendingTool(
        string Name,
        long Sequence,
        JsonObject? Input);

    private sealed class SubagentEntry(string subagentType, string? description, long sequence)
    {
        public string SubagentType { get; set; } = subagentType;

        public string? Description { get; set; } = description;

        public string? LastTool { get; set; }

        public string? LastToolTarget { get; set; }

        public long Sequence { get; } = sequence;
    }

    private sealed class TaskEntry(string id, string subject, string? activeForm, string status, long sequence)
    {
        public string Id { get; } = id;

        public string Subject { get; set; } = subject;

        public string? ActiveForm { get; set; } = activeForm;

        public string Status { get; set; } = status;

        public long UpdatedSequence { get; set; } = sequence;

        public AgentTaskItem ToItem() => new(Id, Subject, ActiveForm, Status);
    }

    // Matches the id in the CLI's TaskCreate result text, e.g. "Task #3 created successfully".
    [GeneratedRegex(@"#(?<id>\d+)", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TaskIdPattern();
}
