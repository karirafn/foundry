using System.Net.Http.Json;
using System.Text.Json;

using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Audits;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Improvement.Scheduling;

public sealed class GetRetrospectiveScheduleEndpoint : RetrospectiveScheduleHost
{
    private static readonly Uri ScheduleUri = new("/api/retrospective/schedule", UriKind.Relative);

    [Fact]
    public async Task BeforeTheFirstAudit_ShowsADueAuditWaitingForAQuietQueue()
    {
        // Arrange
        await FinishIssuesAsync(20, Start.AddDays(-1));

        // Act
        JsonElement body = await GetAsync();

        // Assert
        body.ShouldSatisfyAllConditions(
            () => body.GetProperty("lastAuditAt").ValueKind.ShouldBe(JsonValueKind.Null),
            () => body.GetProperty("running").GetBoolean().ShouldBeFalse(),
            () => body.GetProperty("nextDueAt").ValueKind.ShouldBe(JsonValueKind.Null),
            () => body.GetProperty("issuesFinishedSince").GetInt32().ShouldBe(20),
            () => body.GetProperty("waitingForQuietQueue").GetBoolean().ShouldBeTrue(),
            () => body.GetProperty("lastAudit").ValueKind.ShouldBe(JsonValueKind.Null));
    }

    [Fact]
    public async Task WhileAnAuditRuns_ShowsItsStartAndTheNextDueTimeAndNoWait()
    {
        // Arrange
        await FinishIssuesAsync(20, Start.AddDays(-1));
        await TickAsync();
        await FinishIssuesAsync(3, Start.AddHours(1));

        // Act
        JsonElement body = await GetAsync();

        // Assert
        body.ShouldSatisfyAllConditions(
            () => body.GetProperty("lastAuditAt").GetDateTimeOffset().ShouldBe(Start),
            () => body.GetProperty("running").GetBoolean().ShouldBeTrue(),
            () => body.GetProperty("nextDueAt").GetDateTimeOffset().ShouldBe(Start.AddDays(7)),
            () => body.GetProperty("issuesFinishedSince").GetInt32().ShouldBe(3),
            () => body.GetProperty("waitingForQuietQueue").GetBoolean().ShouldBeFalse());
    }

    [Fact]
    public async Task WhileTheSwitchIsOff_ADueAuditIsNotWaiting()
    {
        // Arrange
        await FinishIssuesAsync(20, Start.AddDays(-1));
        await SetSelfImprovementAsync(false);

        // Act
        JsonElement body = await GetAsync();

        // Assert
        body.GetProperty("waitingForQuietQueue").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task WhileAnAuditWaitsForASlot_ShowsItAsRequestedWithTheReasonItsInputFixed()
    {
        // Arrange
        await FinishIssuesAsync(20, Start.AddDays(-1));
        await TickAsync();

        // Act
        JsonElement body = await GetAsync();

        // Assert
        JsonElement lastAudit = body.GetProperty("lastAudit");
        lastAudit.ShouldSatisfyAllConditions(
            () => lastAudit.GetProperty("status").GetString().ShouldBe("requested"),
            () => lastAudit.GetProperty("result").GetString().ShouldBe("running"),
            () => lastAudit.GetProperty("startedAt").GetDateTimeOffset().ShouldBe(Start),
            () => lastAudit.GetProperty("claimedAt").ValueKind.ShouldBe(JsonValueKind.Null),
            () => lastAudit.GetProperty("runStartedAt").ValueKind.ShouldBe(JsonValueKind.Null),
            () => lastAudit.GetProperty("endedAt").ValueKind.ShouldBe(JsonValueKind.Null),
            () => lastAudit.GetProperty("workerRunId").ValueKind.ShouldBe(JsonValueKind.Null),
            () => lastAudit.GetProperty("sourceHost").ValueKind.ShouldBe(JsonValueKind.Null),
            () => lastAudit.GetProperty("sourceUnavailableReason").GetString().ShouldBe(SourceUnavailableReasons.RepositoryUnset),
            () => lastAudit.GetProperty("failureCategory").ValueKind.ShouldBe(JsonValueKind.Null),
            () => lastAudit.GetProperty("counts").ValueKind.ShouldBe(JsonValueKind.Null),
            () => lastAudit.GetProperty("summary").ValueKind.ShouldBe(JsonValueKind.Null),
            () => lastAudit.GetProperty("friction").GetArrayLength().ShouldBe(0),
            () => lastAudit.GetProperty("failedDuring").ValueKind.ShouldBe(JsonValueKind.Null));
    }

    [Fact]
    public async Task OnceTheAuditsRunHoldsASlot_ShowsItAsClaimedWithTheRunAndTheClaimTime()
    {
        // Arrange
        Guid runId = Guid.NewGuid();
        await FinishIssuesAsync(20, Start.AddDays(-1));
        await TickAsync();
        await ChangeRunningAuditsAsync(audit => audit.Claim(runId, Start.AddMinutes(8)));

        // Act
        JsonElement body = await GetAsync();

        // Assert
        JsonElement lastAudit = body.GetProperty("lastAudit");
        lastAudit.ShouldSatisfyAllConditions(
            () => lastAudit.GetProperty("status").GetString().ShouldBe("claimed"),
            () => lastAudit.GetProperty("result").GetString().ShouldBe("running"),
            () => lastAudit.GetProperty("claimedAt").GetDateTimeOffset().ShouldBe(Start.AddMinutes(8)),
            () => lastAudit.GetProperty("runStartedAt").ValueKind.ShouldBe(JsonValueKind.Null),
            () => lastAudit.GetProperty("workerRunId").GetGuid().ShouldBe(runId),
            () => lastAudit.GetProperty("sourceUnavailableReason").GetString().ShouldBe(SourceUnavailableReasons.RepositoryUnset));
    }

    [Fact]
    public async Task OnceTheAuditsRunStarted_ShowsItAsRunningWithTheStartTimeAndTheRunsSource()
    {
        // Arrange
        Guid runId = Guid.NewGuid();
        await FinishIssuesAsync(20, Start.AddDays(-1));
        await TickAsync();
        await ChangeRunningAuditsAsync(audit =>
        {
            audit.Claim(runId, Start.AddMinutes(8));
            audit.Begin(runId, commit: null, SourceUnavailableReasons.NoRunningCommit, Start.AddMinutes(9));
        });

        // Act
        JsonElement body = await GetAsync();

        // Assert
        JsonElement lastAudit = body.GetProperty("lastAudit");
        lastAudit.ShouldSatisfyAllConditions(
            () => lastAudit.GetProperty("status").GetString().ShouldBe("running"),
            () => lastAudit.GetProperty("result").GetString().ShouldBe("running"),
            () => lastAudit.GetProperty("claimedAt").GetDateTimeOffset().ShouldBe(Start.AddMinutes(8)),
            () => lastAudit.GetProperty("runStartedAt").GetDateTimeOffset().ShouldBe(Start.AddMinutes(9)),
            () => lastAudit.GetProperty("endedAt").ValueKind.ShouldBe(JsonValueKind.Null),
            () => lastAudit.GetProperty("sourceUnavailableReason").GetString().ShouldBe(SourceUnavailableReasons.NoRunningCommit));
    }

    [Fact]
    public async Task AfterACompletedAudit_ShowsItsRunEndAndCounts()
    {
        // Arrange
        Guid runId = Guid.NewGuid();
        await FinishIssuesAsync(20, Start.AddDays(-1));
        await TickAsync();
        await ChangeRunningAuditsAsync(audit =>
            audit.Complete(
                runId,
                commit: null,
                "Runs time out on large repositories.",
                [new AuditFriction("environment", "Slow clone"), new AuditFriction("missing_context", "No CI logs")],
                new AuditCounts(4, 2, 1, 1, 3),
                Start.AddMinutes(30)));

        // Act
        JsonElement body = await GetAsync();

        // Assert
        JsonElement lastAudit = body.GetProperty("lastAudit");
        JsonElement counts = lastAudit.GetProperty("counts");
        JsonElement[] friction = [.. lastAudit.GetProperty("friction").EnumerateArray()];
        lastAudit.ShouldSatisfyAllConditions(
            () => lastAudit.GetProperty("summary").GetString().ShouldBe("Runs time out on large repositories."),
            () => friction.Length.ShouldBe(2),
            () => friction[0].GetProperty("category").GetString().ShouldBe("environment"),
            () => friction[0].GetProperty("note").GetString().ShouldBe("Slow clone"),
            () => friction[1].GetProperty("category").GetString().ShouldBe("missing_context"),
            () => friction[1].GetProperty("note").GetString().ShouldBe("No CI logs"),
            () => lastAudit.GetProperty("failedDuring").ValueKind.ShouldBe(JsonValueKind.Null),
            () => lastAudit.GetProperty("workerRunId").GetGuid().ShouldBe(runId),
            () => lastAudit.GetProperty("endedAt").GetDateTimeOffset().ShouldBe(Start.AddMinutes(30)),
            () => lastAudit.GetProperty("status").GetString().ShouldBe("completed"),
            () => lastAudit.GetProperty("result").GetString().ShouldBe("completed"),
            () => lastAudit.GetProperty("failureCategory").ValueKind.ShouldBe(JsonValueKind.Null),
            () => counts.GetProperty("new").GetInt32().ShouldBe(4),
            () => counts.GetProperty("resighted").GetInt32().ShouldBe(2),
            () => counts.GetProperty("withdrawn").GetInt32().ShouldBe(1),
            () => counts.GetProperty("reverts").GetInt32().ShouldBe(1),
            () => counts.GetProperty("dropped").GetInt32().ShouldBe(3));
    }

    [Fact]
    public async Task AfterAFailedAudit_ShowsItsFailureCategoryReasonAndTheStatusItFailedDuring()
    {
        // Arrange
        Guid runId = Guid.NewGuid();
        await FinishIssuesAsync(20, Start.AddDays(-1));
        await TickAsync();
        await ChangeRunningAuditsAsync(audit =>
        {
            audit.Claim(runId, Start.AddMinutes(8));
            audit.Fail(runId, "timeout", "The run timed out after 30 minutes.", Start.AddMinutes(30));
        });

        // Act
        JsonElement body = await GetAsync();

        // Assert
        JsonElement lastAudit = body.GetProperty("lastAudit");
        lastAudit.ShouldSatisfyAllConditions(
            () => lastAudit.GetProperty("status").GetString().ShouldBe("failed"),
            () => lastAudit.GetProperty("result").GetString().ShouldBe("failed"),
            () => lastAudit.GetProperty("failureCategory").GetString().ShouldBe("timeout"),
            () => lastAudit.GetProperty("failedDuring").GetString().ShouldBe("claimed"),
            () => lastAudit.GetProperty("failureReason").GetString().ShouldBe("The run timed out after 30 minutes."),
            () => lastAudit.GetProperty("summary").ValueKind.ShouldBe(JsonValueKind.Null),
            () => lastAudit.GetProperty("friction").GetArrayLength().ShouldBe(0),
            () => lastAudit.GetProperty("counts").ValueKind.ShouldBe(JsonValueKind.Null));
    }

    [Fact]
    public async Task AfterSeveralAudits_ShowsTheLatestByStart()
    {
        // Arrange
        await FinishIssuesAsync(20, Start.AddDays(-1));
        await TickAsync();
        await ChangeRunningAuditsAsync(audit => audit.Fail(Guid.NewGuid(), "timeout", null, Start.AddMinutes(30)));
        Clock.Advance(TimeSpan.FromDays(8));
        await FinishIssuesAsync(20, Clock.GetUtcNow().AddDays(-1));
        await TickAsync();

        // Act
        JsonElement body = await GetAsync();

        // Assert
        JsonElement lastAudit = body.GetProperty("lastAudit");
        lastAudit.ShouldSatisfyAllConditions(
            () => lastAudit.GetProperty("startedAt").GetDateTimeOffset().ShouldBe(Start.AddDays(8)),
            () => lastAudit.GetProperty("result").GetString().ShouldBe("running"));
    }

    private async Task<JsonElement> GetAsync()
    {
        HttpResponseMessage response = await Client.GetAsync(ScheduleUri, Ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }
}
