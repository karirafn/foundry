using System.Net.Http.Json;
using System.Text.Json;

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
            () => body.GetProperty("waitingForQuietQueue").GetBoolean().ShouldBeTrue());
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

    private async Task<JsonElement> GetAsync()
    {
        HttpResponseMessage response = await Client.GetAsync(ScheduleUri, Ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }
}
