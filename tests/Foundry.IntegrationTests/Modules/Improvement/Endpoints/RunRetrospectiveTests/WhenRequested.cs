using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Settings.Domain.Entities;
using Foundry.Shared.Infrastructure.Outbox;

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Improvement.Endpoints.RunRetrospectiveTests;

public sealed class WhenRequested : IAsyncDisposable
{
    private static readonly Uri RunUri = new("/api/retrospective/run", UriKind.Relative);

    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;
    private readonly RecordingAuditBroadcaster _broadcaster = new();

    public WhenRequested()
    {
        _factory = FoundryWebAppFactory.WithOverrides(services =>
        {
            services.RemoveAll<IAuditBroadcaster>();
            services.AddSingleton<IAuditBroadcaster>(_broadcaster);
        });
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task WhenSelfImprovementIsOnAndNoAuditRuns_OpensAnAuditWithItsPacketAndRequestsItsRetrospective()
    {
        // Act
        HttpResponseMessage response = await _client.PostAsync(RunUri, content: null, TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Guid auditId = body.RootElement.GetProperty("auditId").GetGuid();

        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        Audit audit = await dbContext.Set<Audit>().AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        MetricsPacket packet = await dbContext.Set<MetricsPacket>().AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        List<OutboxMessage> messages = await dbContext.Set<OutboxMessage>().AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
        audit.ShouldSatisfyAllConditions(
            () => audit.Id.Value.ShouldBe(auditId),
            () => audit.Status.ShouldBe(AuditStatus.Requested),
            () => audit.IsRunning.ShouldBeTrue(),
            () => audit.PacketId.ShouldBe(packet.Id),
            () => packet.AuditId.ShouldBe(auditId),
            () => messages.ShouldContain(m => m.Type.Contains(nameof(RetrospectiveRequested), StringComparison.Ordinal)
                && m.Payload.Contains(auditId.ToString(), StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task WhenTheAuditOpens_PushesItsRequestedSnapshot()
    {
        // Act
        HttpResponseMessage response = await _client.PostAsync(RunUri, content: null, TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        AuditSnapshot pushed = _broadcaster.Sent.ShouldHaveSingleItem();
        pushed.ShouldSatisfyAllConditions(
            () => pushed.Status.ShouldBe("requested"),
            () => pushed.Result.ShouldBe("running"),
            () => pushed.EndedAt.ShouldBeNull());
    }

    [Fact]
    public async Task WhenTheRequestedAuditIsStillWaiting_ReturnsConflictAndPushesNothingMore()
    {
        // Arrange
        (await _client.PostAsync(RunUri, content: null, TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.Accepted);

        // Act
        HttpResponseMessage response = await _client.PostAsync(RunUri, content: null, TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        _broadcaster.Sent.ShouldHaveSingleItem().Status.ShouldBe("requested");
    }

    [Fact]
    public async Task WhenAnAuditIsRunning_ReturnsConflictNamingTheRunningAudit()
    {
        // Arrange
        (await _client.PostAsync(RunUri, content: null, TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.Accepted);

        // Act
        HttpResponseMessage response = await _client.PostAsync(RunUri, content: null, TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadProblemAsync(response)).Type.ShouldBe("tag:foundry,2026:problems/Improvement.AuditRunning");
        await AuditCountShouldBeAsync(1);
    }

    [Fact]
    public async Task WhenSelfImprovementIsOff_ReturnsConflictAndOpensNoAudit()
    {
        // Arrange
        await TurnSelfImprovementOffAsync();

        // Act
        HttpResponseMessage response = await _client.PostAsync(RunUri, content: null, TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadProblemAsync(response)).Type.ShouldBe("tag:foundry,2026:problems/Improvement.SelfImprovementOff");
        await AuditCountShouldBeAsync(0);
    }

    private static async Task<ProblemDetails> ReadProblemAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken)).ShouldNotBeNull();

    private async Task AuditCountShouldBeAsync(int expected)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        (await dbContext.Set<Audit>().CountAsync(TestContext.Current.CancellationToken)).ShouldBe(expected);
    }

    private async Task TurnSelfImprovementOffAsync()
    {
        // SettingsSeeder is a hosted service and is removed in tests, so the settings row is seeded here.
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        GlobalSettings settings = GlobalSettings.Create();
        settings.UpdateSelfImprovement(false);
        dbContext.Set<GlobalSettings>().Add(settings);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
