using System.Net;
using System.Net.Http.Json;

using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;
using Foundry.Testing;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.DeadLetters.DeadLetterEndpointsTests;

public sealed class WhenTheOperatorActsOnDeadLetters : IAsyncDisposable
{
    private readonly CapturingSystemNotificationBroadcaster _broadcaster = new();
    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenTheOperatorActsOnDeadLetters()
    {
        _factory = FoundryWebAppFactory.WithOverrides(services =>
        {
            services.RemoveAll<ISystemNotificationBroadcaster>();
            services.AddSingleton<ISystemNotificationBroadcaster>(_broadcaster);
        });
        _client = _factory.CreateClient();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Replay_MakesEveryDeadLetterDueAgainAndAnswersTheNumberOfRows()
    {
        // Arrange
        Guid first = await DeadLetterSeeder.SeedDeadLetterAsync(_factory, "first", Ct);
        Guid second = await DeadLetterSeeder.SeedDeadLetterAsync(_factory, "second", Ct);

        // Act
        int replayed = await ReplayAsync();

        // Assert
        replayed.ShouldBe(2);
        foreach (Guid id in new[] { first, second })
        {
            OutboxMessage? stored = await DeadLetterSeeder.FindAsync(_factory, id, Ct);
            stored.ShouldNotBeNull();
            stored.Attempts.ShouldBe(0);
            stored.NextAttemptAt.ShouldBeNull();
        }
    }

    [Fact]
    public async Task Replay_WhenNoneRemain_BroadcastsThatTheBannerClears()
    {
        // Arrange
        await DeadLetterSeeder.SeedDeadLetterAsync(_factory, "only", Ct);

        // Act
        await ReplayAsync();

        // Assert
        _broadcaster.SentNotifications.ShouldBe([new SystemNotification("dead-letters", false, string.Empty)]);
    }

    [Fact]
    public async Task Replay_WhenNoDeadLetterExists_Answers200With0AndBroadcastsNothing()
    {
        // Act
        int replayed = await ReplayAsync();

        // Assert
        replayed.ShouldBe(0);
        _broadcaster.SentNotifications.ShouldBeEmpty();
    }

    [Fact]
    public async Task Discard_DeletesEveryDeadLetterAndAnswersTheNumberOfRows()
    {
        // Arrange
        Guid first = await DeadLetterSeeder.SeedDeadLetterAsync(_factory, "first", Ct);
        Guid second = await DeadLetterSeeder.SeedDeadLetterAsync(_factory, "second", Ct);

        // Act
        int discarded = await DiscardAsync();

        // Assert
        discarded.ShouldBe(2);
        (await DeadLetterSeeder.FindAsync(_factory, first, Ct)).ShouldBeNull();
        (await DeadLetterSeeder.FindAsync(_factory, second, Ct)).ShouldBeNull();
        _broadcaster.SentNotifications.ShouldBe([new SystemNotification("dead-letters", false, string.Empty)]);
    }

    [Fact]
    public async Task Discard_WhenNoDeadLetterExists_Answers200With0()
    {
        // Act
        int discarded = await DiscardAsync();

        // Assert
        discarded.ShouldBe(0);
    }

    private async Task<int> ReplayAsync()
    {
        using HttpResponseMessage response = await _client.PostAsync(
            new Uri("/api/system/dead-letters/replay", UriKind.Relative),
            content: null,
            Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<int>(Ct);
    }

    private async Task<int> DiscardAsync()
    {
        using HttpResponseMessage response = await _client.DeleteAsync(
            new Uri("/api/system/dead-letters", UriKind.Relative),
            Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<int>(Ct);
    }
}
