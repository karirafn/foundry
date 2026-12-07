using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.Activity;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Activity.AgentActivityProjectionTests;

public sealed class Apply
{
    private static readonly DateTimeOffset ReceivedAt = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);

    private readonly AgentActivityProjection _sut = new();

    [Theory]
    [InlineData("Cloning into '/workspace'...")]
    [InlineData("{not json")]
    [InlineData("""{"no_type":"object"}""")]
    [InlineData("")]
    public void WhenLineIsNotAStreamJsonEvent_ReturnsFalseAndLeavesLastEventAtUnset(string line)
    {
        // Act
        bool applied = _sut.Apply(line, ReceivedAt);

        // Assert
        applied.ShouldBeFalse();
        Snapshot().LastEventAt.ShouldBeNull();
    }

    [Fact]
    public void WhenThinkingTokensEventArrives_AdvancesLastEventAtFromDockerTimestamp()
    {
        // Arrange
        string line = """2026-11-02T10:15:30.123456789Z {"type":"system","subtype":"thinking_tokens","tokens":12}""";

        // Act
        bool applied = _sut.Apply(line, ReceivedAt);

        // Assert
        applied.ShouldBeTrue();
        Snapshot().LastEventAt.ShouldNotBeNull().ShouldBe(
            new DateTimeOffset(2026, 11, 2, 10, 15, 30, 123, TimeSpan.Zero),
            TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public void WhenEventHasNoTimestamp_UsesReceivedAt()
    {
        // Act
        _sut.Apply("""{"type":"system","subtype":"hook_started"}""", ReceivedAt);

        // Assert
        Snapshot().LastEventAt.ShouldBe(ReceivedAt);
    }

    [Fact]
    public void WhenTaskCreateResultArrives_AddsTaskWithIdFromResultText()
    {
        // Arrange
        ApplyToolUse("c1", "TaskCreate", """{"subject":"Run tests","activeForm":"Running tests","description":"d"}""");

        // Act
        ApplyToolResult("c1", "Task #4 created successfully: Run tests");

        // Assert
        AgentTaskItem task = Snapshot().Tasks.ShouldHaveSingleItem();
        task.ShouldBe(new AgentTaskItem("4", "Run tests", "Running tests", "pending"));
    }

    [Fact]
    public void WhenTaskCreateResultIsStructured_UsesStructuredTaskId()
    {
        // Arrange
        ApplyToolUse("c1", "TaskCreate", """{"subject":"Plan"}""");

        // Act
        _sut.Apply(
            """{"type":"user","tool_use_result":{"task":{"id":"17","subject":"Plan"}},"message":{"content":[{"type":"tool_result","tool_use_id":"c1","content":"ok"}]}}""",
            ReceivedAt);

        // Assert
        Snapshot().Tasks.ShouldHaveSingleItem().Id.ShouldBe("17");
    }

    [Fact]
    public void WhenTaskUpdatesArrive_TracksCurrentTaskAndCompletedCount()
    {
        // Arrange
        CreateTask("c1", "1", "Explore", "Exploring");
        CreateTask("c2", "2", "Implement", "Implementing");
        CreateTask("c3", "3", "Test", "Running tests");

        // Act
        ApplyToolUse("u1", "TaskUpdate", """{"taskId":"1","status":"completed"}""");
        ApplyToolUse("u2", "TaskUpdate", """{"taskId":"2","status":"in_progress"}""");

        // Assert
        AgentActivity snapshot = Snapshot();
        snapshot.Tasks.Count.ShouldBe(3);
        snapshot.CompletedTaskCount.ShouldBe(1);
        snapshot.CurrentTask.ShouldNotBeNull().ActiveForm.ShouldBe("Implementing");
    }

    [Fact]
    public void WhenTaskUpdateDeletesTask_RemovesItFromTheList()
    {
        // Arrange
        CreateTask("c1", "1", "Explore", "Exploring");

        // Act
        ApplyToolUse("u1", "TaskUpdate", """{"taskId":"1","status":"deleted"}""");

        // Assert
        Snapshot().Tasks.ShouldBeEmpty();
    }

    [Fact]
    public void WhenToolUseHasNoResultYet_ItIsTheInFlightTool()
    {
        // Act
        ApplyToolUse("t1", "Bash", """{"command":"dotnet test"}""");

        // Assert
        Snapshot().InFlightTool.ShouldBe(new InFlightTool("Bash", "dotnet test"));
    }

    [Fact]
    public void WhenToolResultArrives_ClearsTheInFlightTool()
    {
        // Arrange
        ApplyToolUse("t1", "Bash", """{"command":"dotnet test"}""");

        // Act
        ApplyToolResult("t1", "ok");

        // Assert
        Snapshot().InFlightTool.ShouldBeNull();
    }

    [Fact]
    public void WhenAgentAndSubagentToolArePending_InFlightToolIsTheSubagentTool()
    {
        // Arrange
        ApplyToolUse("a1", "Agent", """{"subagent_type":"developer","description":"Implement"}""");

        // Act
        ApplyToolUse("t1", "Read", """{"file_path":"/workspace/A.cs"}""", parentToolUseId: "a1");

        // Assert
        Snapshot().InFlightTool.ShouldNotBeNull().Name.ShouldBe("Read");
    }

    [Fact]
    public void WhenAgentIsCalled_TracksSubagentWithTypeAndDescription()
    {
        // Act
        ApplyToolUse("a1", "Agent", """{"subagent_type":"developer","description":"Implement parser"}""");

        // Assert
        ActiveSubagent subagent = Snapshot().Subagents.ShouldHaveSingleItem();
        subagent.ShouldBe(new ActiveSubagent("developer", "Implement parser", null, null));
    }

    [Fact]
    public void WhenSubagentRunsTools_RecordsLastTool()
    {
        // Arrange
        ApplyToolUse("a1", "Agent", """{"subagent_type":"developer","description":"Implement"}""");
        ApplySystem("""{"type":"system","subtype":"task_started","task_id":"t-1","tool_use_id":"a1","description":"Implement"}""");

        // Act
        ApplyToolUse("x1", "Grep", """{"pattern":"Foo"}""", parentToolUseId: "a1");
        ApplySystem("""{"type":"system","subtype":"task_progress","task_id":"t-1","last_tool_name":"Edit"}""");

        // Assert
        Snapshot().Subagents.ShouldHaveSingleItem().LastTool.ShouldBe("Edit");
    }

    [Theory]
    [InlineData("Read", """{"file_path":"/workspace/src/A.cs","limit":40}""", "/workspace/src/A.cs")]
    [InlineData("Edit", """{"file_path":"/workspace/src/B.cs","old_string":"a","new_string":"b"}""", "/workspace/src/B.cs")]
    [InlineData("Write", """{"file_path":"/workspace/src/C.cs","content":"x"}""", "/workspace/src/C.cs")]
    [InlineData("Grep", """{"pattern":"screenshot","path":"/workspace"}""", "screenshot")]
    [InlineData("Glob", """{"pattern":"**/*.spec.ts"}""", "**/*.spec.ts")]
    [InlineData("Bash", """{"command":"dotnet test","description":"Run tests"}""", "dotnet test")]
    public void WhenMappedToolIsInFlight_TargetIsItsMappedInputField(string tool, string input, string target)
    {
        // Act
        ApplyToolUse("t1", tool, input);

        // Assert
        Snapshot().InFlightTool.ShouldBe(new InFlightTool(tool, target));
    }

    [Theory]
    [InlineData("WebFetch", """{"url":"https://example.com","prompt":"p"}""")]
    [InlineData("Skill", """{"skill":"code-review"}""")]
    [InlineData("TaskCreate", """{"subject":"Plan"}""")]
    [InlineData("mcp__docs__read", """{"file_path":"/workspace/A.cs"}""")]
    [InlineData("read", """{"file_path":"/workspace/A.cs"}""")]
    public void WhenUnmappedToolIsInFlight_TargetIsNull(string tool, string input)
    {
        // Act
        ApplyToolUse("t1", tool, input);

        // Assert
        Snapshot().InFlightTool.ShouldBe(new InFlightTool(tool, null));
    }

    [Theory]
    [InlineData("Read", """{"limit":40}""")]
    [InlineData("Read", """{"file_path":42}""")]
    [InlineData("Grep", """{"pattern":null}""")]
    [InlineData("Bash", """{"command":["dotnet","test"]}""")]
    [InlineData("Bash", """{"command":"  \n\t "}""")]
    public void WhenMappedFieldIsMissingNotAStringOrBlank_TargetIsNull(string tool, string input)
    {
        // Act
        ApplyToolUse("t1", tool, input);

        // Assert
        Snapshot().InFlightTool.ShouldBe(new InFlightTool(tool, null));
    }

    [Fact]
    public void WhenTargetSpansLines_CollapsesItsWhitespace()
    {
        // Act
        ApplyToolUse("t1", "Bash", """{"command":"cd /workspace &&\n   dotnet\ttest"}""");

        // Assert
        Snapshot().InFlightTool.ShouldNotBeNull().Target.ShouldBe("cd /workspace && dotnet test");
    }

    [Fact]
    public void WhenTargetIsLongerThan120Characters_TruncatesItWithAnEllipsis()
    {
        // Arrange
        string command = "echo " + new string('x', 300);

        // Act
        ApplyToolUse("t1", "Bash", $$"""{"command":"{{command}}"}""");

        // Assert
        Snapshot().InFlightTool.ShouldNotBeNull().Target.ShouldBe(command[..120] + "…");
    }

    [Fact]
    public void WhenTargetIsExactly120Characters_KeepsItWhole()
    {
        // Arrange
        string command = "echo " + new string('x', 115);

        // Act
        ApplyToolUse("t1", "Bash", $$"""{"command":"{{command}}"}""");

        // Assert
        Snapshot().InFlightTool.ShouldNotBeNull().Target.ShouldBe(command);
    }

    [Fact]
    public void WhenCommandContainsSecret_TargetHoldsTheRedactedCommand()
    {
        // Arrange
        string token = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789";

        // Act
        ApplyToolUse("t1", "Bash", $$"""{"command":"gh auth login --with-token {{token}} && git push https://x-access-token:{{token}}@github.com/o/r"}""");

        // Assert
        Snapshot().InFlightTool.ShouldNotBeNull().Target
            .ShouldBe("gh auth login --with-token *** && git push https://***@github.com/o/r");
    }

    [Fact]
    public void WhenQuotedSecretStraddlesTheTruncationBoundary_NoPartOfItLeaks()
    {
        // Arrange: the closing quote sits past character 120, so truncating before redacting would
        // leave the quoted value half-masked.
        string padding = "echo " + new string('x', 75);
        string command = padding + " CLAUDE_CODE_OAUTH_TOKEN='alpha bravo charlie delta echo' && run";

        // Act
        ApplyToolUse("t1", "Bash", $$"""{"command":"{{command}}"}""");

        // Assert
        Snapshot().InFlightTool.ShouldNotBeNull().Target
            .ShouldBe(padding + " CLAUDE_CODE_OAUTH_TOKEN=*** && run");
    }

    [Fact]
    public void WhenSubagentRunsAMappedTool_RecordsItsLastToolTarget()
    {
        // Arrange
        ApplyToolUse("a1", "Agent", """{"subagent_type":"developer","description":"Implement"}""");

        // Act
        ApplyToolUse("x1", "Read", """{"file_path":"/workspace/src/A.cs"}""", parentToolUseId: "a1");

        // Assert
        Snapshot().Subagents.ShouldHaveSingleItem()
            .ShouldBe(new ActiveSubagent("developer", "Implement", "Read", "/workspace/src/A.cs"));
    }

    [Fact]
    public void WhenTaskProgressNamesTheSubagentsLastTool_ClearsItsLastToolTarget()
    {
        // Arrange
        ApplyToolUse("a1", "Agent", """{"subagent_type":"developer","description":"Implement"}""");
        ApplySystem("""{"type":"system","subtype":"task_started","task_id":"t-1","tool_use_id":"a1","description":"Implement"}""");
        ApplyToolUse("x1", "Grep", """{"pattern":"Foo"}""", parentToolUseId: "a1");

        // Act
        ApplySystem("""{"type":"system","subtype":"task_progress","task_id":"t-1","last_tool_name":"Edit"}""");

        // Assert
        ActiveSubagent subagent = Snapshot().Subagents.ShouldHaveSingleItem();
        subagent.LastTool.ShouldBe("Edit");
        subagent.LastToolTarget.ShouldBeNull();
    }

    [Fact]
    public void WhenParallelSubagentsRun_TracksThemSeparatelyAndRemovesOnCompletion()
    {
        // Arrange
        ApplyToolUse("a1", "Agent", """{"subagent_type":"Explore","description":"Find A"}""");
        ApplyToolUse("a2", "Agent", """{"subagent_type":"Explore","description":"Find B"}""");
        ApplySystem("""{"type":"system","subtype":"task_started","task_id":"t-1","tool_use_id":"a1"}""");
        ApplySystem("""{"type":"system","subtype":"task_started","task_id":"t-2","tool_use_id":"a2"}""");

        // Act
        ApplySystem("""{"type":"system","subtype":"task_notification","task_id":"t-1","status":"completed"}""");

        // Assert
        Snapshot().Subagents.ShouldHaveSingleItem().Description.ShouldBe("Find B");
    }

    [Fact]
    public void WhenStreamHasSkillNestedSubagentAndPendingTool_SnapshotKeepsSubagentsAndInFlightToolName()
    {
        // Arrange
        ApplyToolUse("s1", "Skill", """{"skill":"code-review","args":"high"}""");
        ApplyToolUse("a1", "Agent", """{"subagent_type":"developer","description":"Implement"}""");

        // Act
        ApplyToolUse("a2", "Agent", """{"subagent_type":"Explore","description":"Look"}""", parentToolUseId: "a1");
        ApplyToolUse("t1", "Grep", """{"pattern":"Foo"}""", parentToolUseId: "a2");

        // Assert
        AgentActivity snapshot = Snapshot();
        snapshot.Subagents.ShouldBe([
            new ActiveSubagent("developer", "Implement", "Agent", null),
            new ActiveSubagent("Explore", "Look", "Grep", "Foo"),
        ]);
        snapshot.InFlightTool.ShouldBe(new InFlightTool("Grep", "Foo"));
    }

    [Fact]
    public void WhenTaskStartedHasNoAgentCall_TracksTheSubagent()
    {
        // Act
        ApplySystem("""{"type":"system","subtype":"task_started","task_id":"t-9","subagent_type":"reviewer","description":"Review","spawn_depth":3}""");

        // Assert
        Snapshot().Subagents.ShouldHaveSingleItem().ShouldBe(new ActiveSubagent("reviewer", "Review", null, null));
    }

    [Fact]
    public void WhenTaskStartedIsNotASubagent_IsIgnored()
    {
        // Act
        ApplySystem("""{"type":"system","subtype":"task_started","task_id":"b-1","description":"npm run dev"}""");

        // Assert
        Snapshot().Subagents.ShouldBeEmpty();
    }

    [Fact]
    public void WhenAssistantMessageIsEmittedPerContentBlock_SumsBillableInputOncePerMessageId()
    {
        // Arrange
        const string usage = """{"input_tokens":10,"output_tokens":20,"cache_read_input_tokens":300,"cache_creation_input_tokens":40}""";

        // Act
        _sut.Apply($$$"""{"type":"assistant","message":{"id":"m1","usage":{{{usage}}},"content":[{"type":"text","text":"a"}]}}""", ReceivedAt);
        _sut.Apply($$$"""{"type":"assistant","message":{"id":"m1","usage":{{{usage}}},"content":[{"type":"text","text":"b"}]}}""", ReceivedAt);
        _sut.Apply($$$"""{"type":"assistant","message":{"id":"m2","usage":{{{usage}}},"content":[{"type":"text","text":"c"}]}}""", ReceivedAt);

        // Assert
        // Billable input = (10 + 300 + 40) per message, two distinct messages; streamed
        // output_tokens is a start-of-message stub, so output stays unknown while live.
        Snapshot().Tokens.ShouldBe(new AgentTokenTotals(700, null));
    }

    [Fact]
    public void WhenResultEventCarriesModelUsage_ReportsFinalOutputSummedAcrossModels()
    {
        // Arrange
        _sut.Apply("""{"type":"assistant","message":{"id":"m1","usage":{"input_tokens":1,"output_tokens":2,"cache_read_input_tokens":3,"cache_creation_input_tokens":4},"content":[{"type":"text","text":"a"}]}}""", ReceivedAt);

        // Act
        _sut.Apply("""{"type":"result","subtype":"success","modelUsage":{"claude-opus-5-5":{"inputTokens":1,"outputTokens":700,"cacheReadInputTokens":3,"cacheCreationInputTokens":4},"claude-haiku-5-5":{"inputTokens":5,"outputTokens":14,"cacheReadInputTokens":0,"cacheCreationInputTokens":0}}}""", ReceivedAt);

        // Assert
        Snapshot().Tokens.ShouldBe(new AgentTokenTotals(8, 714));
    }

    [Fact]
    public void WhenRunContinuesAfterResult_OutputIsHiddenAgain()
    {
        // Arrange — the claude -c transient retry resumes after a result event
        _sut.Apply("""{"type":"result","subtype":"error","modelUsage":{"claude-opus-5-5":{"inputTokens":1,"outputTokens":700,"cacheReadInputTokens":0,"cacheCreationInputTokens":0}}}""", ReceivedAt);

        // Act
        _sut.Apply("""{"type":"assistant","message":{"id":"m2","usage":{"input_tokens":1,"output_tokens":2,"cache_read_input_tokens":0,"cache_creation_input_tokens":0},"content":[{"type":"text","text":"a"}]}}""", ReceivedAt);

        // Assert
        Snapshot().Tokens.OutputTokens.ShouldBeNull();
    }

    [Fact]
    public void WhenSystemInitRepeats_ProjectionContinues()
    {
        // Arrange
        ApplySystem("""{"type":"system","subtype":"init","model":"claude"}""");
        CreateTask("c1", "1", "Explore", "Exploring");

        // Act
        ApplySystem("""{"type":"system","subtype":"init","model":"claude"}""");

        // Assert
        Snapshot().Tasks.ShouldHaveSingleItem();
    }

    [Fact]
    public void WhenResultArrives_ClearsPendingToolsAndSubagentsButKeepsTasks()
    {
        // Arrange
        CreateTask("c1", "1", "Explore", "Exploring");
        ApplyToolUse("a1", "Agent", """{"subagent_type":"developer"}""");
        ApplyToolUse("t1", "Bash", """{"command":"sleep 1"}""");

        // Act
        ApplySystem("""{"type":"result","subtype":"error_during_execution","is_error":true}""");

        // Assert
        AgentActivity snapshot = Snapshot();
        snapshot.InFlightTool.ShouldBeNull();
        snapshot.Subagents.ShouldBeEmpty();
        snapshot.Tasks.ShouldHaveSingleItem();
    }

    [Fact]
    public void WhenSubagentDescriptionContainsSecret_RedactsIt()
    {
        // Arrange
        string token = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789";

        // Act
        ApplyToolUse("a1", "Agent", $$"""{"subagent_type":"developer","description":"push https://x-access-token:{{token}}@github.com/o/r"}""");

        // Assert
        Snapshot().Subagents.ShouldHaveSingleItem().Description.ShouldNotBeNull().ShouldNotContain(token);
    }

    [Fact]
    public void WhenBackgroundTasksChanged_ListsTheTasksInEventOrder()
    {
        // Act: the first task is a worker log line captured from CLI 2.1.319 (uuid and session_id elided).
        ApplySystem("""{"type":"system","subtype":"background_tasks_changed","tasks":[{"task_id":"b9gv898ty","run_id":"0mwgmyzmf-000393e4","task_type":"local_bash","description":"timeout 3000 dotnet test 2>&1 | tail -40 > /tmp/dotnet-test.log; tail -30 /tmp/dotnet-test.log"},{"task_id":"c2","task_type":"local_bash","description":"npx ng test"}]}""");

        // Assert
        Snapshot().BackgroundTasks.ShouldBe(
        [
            new BackgroundTask("local_bash", "timeout 3000 dotnet test 2>&1 | tail -40 > /tmp/dotnet-test.log; tail -30 /tmp/dotnet-test.log"),
            new BackgroundTask("local_bash", "npx ng test"),
        ]);
    }

    [Fact]
    public void WhenBackgroundTasksChangedAgain_TheNewSetReplacesThePrevious()
    {
        // Arrange
        ApplySystem("""{"type":"system","subtype":"background_tasks_changed","tasks":[{"task_id":"a","task_type":"local_bash","description":"dotnet test"},{"task_id":"b","task_type":"local_bash","description":"npm test"}]}""");

        // Act: task "a" completed, so the full live set now holds only "b".
        ApplySystem("""{"type":"system","subtype":"background_tasks_changed","tasks":[{"task_id":"b","task_type":"local_bash","description":"npm test"}]}""");

        // Assert
        Snapshot().BackgroundTasks.ShouldHaveSingleItem().ShouldBe(new BackgroundTask("local_bash", "npm test"));
    }

    [Fact]
    public void WhenBackgroundTasksChangedIsEmpty_ClearsTheList()
    {
        // Arrange
        ApplySystem("""{"type":"system","subtype":"background_tasks_changed","tasks":[{"task_id":"a","task_type":"local_bash","description":"dotnet test"}]}""");

        // Act
        ApplySystem("""{"type":"system","subtype":"background_tasks_changed","tasks":[]}""");

        // Assert
        Snapshot().BackgroundTasks.ShouldBeEmpty();
    }

    [Fact]
    public void WhenResultArrives_KeepsBackgroundTasks()
    {
        // Arrange
        ApplySystem("""{"type":"system","subtype":"background_tasks_changed","tasks":[{"task_id":"a","task_type":"local_bash","description":"dotnet test"}]}""");

        // Act
        ApplySystem("""{"type":"result","subtype":"success","is_error":false}""");

        // Assert
        Snapshot().BackgroundTasks.ShouldHaveSingleItem().Description.ShouldBe("dotnet test");
    }

    [Fact]
    public void WhenBackgroundTaskDescriptionContainsSecret_RedactsIt()
    {
        // Arrange
        string token = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789";

        // Act
        ApplySystem($$"""{"type":"system","subtype":"background_tasks_changed","tasks":[{"task_id":"a","task_type":"local_bash","description":"git push https://x-access-token:{{token}}@github.com/o/r"}]}""");

        // Assert
        Snapshot().BackgroundTasks.ShouldHaveSingleItem().Description.ShouldNotContain(token);
    }

    [Fact]
    public void WhenBackgroundTaskDescriptionIsLong_CollapsesItToTheSummaryLength()
    {
        // Arrange
        string command = "echo " + new string('x', 400);

        // Act
        ApplySystem($$"""{"type":"system","subtype":"background_tasks_changed","tasks":[{"task_id":"a","task_type":"local_bash","description":"{{command}}"}]}""");

        // Assert
        Snapshot().BackgroundTasks.ShouldHaveSingleItem().Description.ShouldBe(command[..200] + "…");
    }

    [Fact]
    public void WhenBackgroundTaskHasBlankDescriptionAndNoType_KeepsItWithEmptyText()
    {
        // Act
        ApplySystem("""{"type":"system","subtype":"background_tasks_changed","tasks":[{"task_id":"a","description":"   "}]}""");

        // Assert
        Snapshot().BackgroundTasks.ShouldHaveSingleItem().ShouldBe(new BackgroundTask(string.Empty, string.Empty));
    }

    private void CreateTask(string toolUseId, string taskId, string subject, string activeForm)
    {
        ApplyToolUse(toolUseId, "TaskCreate", $$"""{"subject":"{{subject}}","activeForm":"{{activeForm}}"}""");
        ApplyToolResult(toolUseId, $"Task #{taskId} created successfully: {subject}");
    }

    private void ApplyToolUse(string id, string name, string input, string? parentToolUseId = null)
    {
        string parent = parentToolUseId is null ? "null" : $"\"{parentToolUseId}\"";
        _sut.Apply(
            $$$"""{"type":"assistant","parent_tool_use_id":{{{parent}}},"message":{"content":[{"type":"tool_use","id":"{{{id}}}","name":"{{{name}}}","input":{{{input}}}}]}}""",
            ReceivedAt);
    }

    private void ApplyToolResult(string toolUseId, string content)
    {
        _sut.Apply(
            $$$"""{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"{{{toolUseId}}}","content":"{{{content}}}"}]}}""",
            ReceivedAt);
    }

    private void ApplySystem(string line) => _sut.Apply(line, ReceivedAt);

    [Fact]
    public void Snapshot_CarriesTheRoleOfTheRun()
    {
        // Act
        AgentActivity activity = _sut.Snapshot(WorkerRunId.New(), Guid.NewGuid(), "triage", DateTimeOffset.UnixEpoch);

        // Assert
        activity.Role.ShouldBe("triage");
    }

    private AgentActivity Snapshot() => _sut.Snapshot(WorkerRunId.New(), Guid.NewGuid(), "implement", DateTimeOffset.UnixEpoch);
}
