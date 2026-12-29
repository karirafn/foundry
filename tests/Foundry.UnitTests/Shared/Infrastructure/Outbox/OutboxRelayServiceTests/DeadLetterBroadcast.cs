using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Infrastructure.Outbox.OutboxRelayServiceTests;

public sealed class DeadLetterBroadcast : IAsyncDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly OutboxOptions Options = new() { MaxAttempts = 2 };

    private readonly SqliteConnection _connection;
    private readonly RecordingRelayEventHandler _recording = new();
    private readonly SwitchableFailingHandler _failing = new();
    private readonly ServiceProvider _serviceProvider;
    private readonly RelayClock _clock = new(Start);

    public DeadLetterBroadcast()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        HandlerDedupIdentityRegistry registry = new();
        registry.Register(typeof(RecordingRelayEventHandler));
        registry.Register(typeof(SwitchableFailingHandler));

        ServiceCollection services = new();
        services.AddScoped<IntegrationEventCollector>();
        services.AddScoped<OutboxSaveChangesInterceptor>();
        services.AddSingleton(registry);
        services.AddScoped<IIntegrationEventProcessor, IntegrationEventProcessor>();
        services.AddScoped<IIntegrationEventHandler<TestRelayEvent>>(_ => _recording);
        services.AddScoped<IIntegrationEventHandler<TestRelayEvent>>(_ => _failing);
        services.AddDbContext<FoundryDbContext>((sp, options) =>
        {
            options.UseSqlite(_connection);
            options.AddInterceptors(sp.GetRequiredService<OutboxSaveChangesInterceptor>());
        });
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<FoundryDbContext>());
        _serviceProvider = services.BuildServiceProvider();

        using IServiceScope scope = _serviceProvider.CreateScope();
        scope.ServiceProvider.GetRequiredService<FoundryDbContext>().Database.EnsureCreated();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _serviceProvider.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WhenAFailureIsTheLast_BroadcastsTheDeadLetterBanner()
    {
        // Arrange
        CapturingSystemNotificationBroadcaster broadcaster = new();
        OutboxRelayService sut = CreateSut(broadcaster);
        _failing.Fails = true;
        await SeedAsync(new TestRelayEvent("Poison"));

        // Act
        await TickTimesAsync(sut, Options.MaxAttempts);

        // Assert
        broadcaster.SentNotifications.ShouldBe(
        [
            new SystemNotification(
                OutboxDeadLetterNotification.Category,
                true,
                "1 internal event could not be delivered: TestRelayEvent (1)."),
        ]);
    }

    [Fact]
    public async Task WhenAFailureLeavesAttempts_DoesNotBroadcast()
    {
        // Arrange
        CapturingSystemNotificationBroadcaster broadcaster = new();
        OutboxRelayService sut = CreateSut(broadcaster);
        _failing.Fails = true;
        await SeedAsync(new TestRelayEvent("Flaky"));

        // Act
        await TickTimesAsync(sut, Options.MaxAttempts - 1);

        // Assert
        broadcaster.SentNotifications.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenAnUnresolvableTypeFailsForTheLastTime_BroadcastsTheDeadLetterBanner()
    {
        // Arrange
        CapturingSystemNotificationBroadcaster broadcaster = new();
        OutboxRelayService sut = CreateSut(broadcaster);
        await SeedUnresolvableAsync();

        // Act
        await TickTimesAsync(sut, Options.MaxAttempts);

        // Assert
        SystemNotification notification = broadcaster.SentNotifications.ShouldHaveSingleItem();
        notification.Category.ShouldBe(OutboxDeadLetterNotification.Category);
        notification.IsActive.ShouldBeTrue();
        notification.Message.ShouldBe("1 internal event could not be delivered: GoneEvent (1).");
    }

    [Fact]
    public async Task WhenTheBroadcastThrows_TheTickCompletesAndTheFailureIsRecorded()
    {
        // Arrange
        OutboxRelayService sut = CreateSut(new ThrowingBroadcaster());
        _failing.Fails = true;
        Guid id = await SeedAsync(new TestRelayEvent("Poison"));

        // Act
        await TickTimesAsync(sut, Options.MaxAttempts);

        // Assert
        OutboxMessage stored = await LoadAsync(id);
        stored.Attempts.ShouldBe(Options.MaxAttempts);
    }

    [Fact]
    public async Task WhenAReplayedRowIsDelivered_DoesNotBroadcast()
    {
        // Arrange
        CapturingSystemNotificationBroadcaster broadcaster = new();
        OutboxRelayService sut = CreateSut(broadcaster);
        _failing.Fails = true;
        Guid id = await SeedAsync(new TestRelayEvent("Recovers"));
        await TickTimesAsync(sut, Options.MaxAttempts);
        await ReplayAsync();
        _failing.Fails = false;

        // Act
        await sut.TickForTest(Ct);

        // Assert
        broadcaster.SentNotifications.Count.ShouldBe(1);
        (await LoadAsync(id)).ProcessedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenAReplayedRowFailsEveryAttemptAgain_BroadcastsTheBannerAgain()
    {
        // Arrange
        CapturingSystemNotificationBroadcaster broadcaster = new();
        OutboxRelayService sut = CreateSut(broadcaster);
        _failing.Fails = true;
        await SeedAsync(new TestRelayEvent("Poison"));
        await TickTimesAsync(sut, Options.MaxAttempts);
        await ReplayAsync();

        // Act
        await TickTimesAsync(sut, Options.MaxAttempts);

        // Assert
        broadcaster.SentNotifications.Count.ShouldBe(2);
        broadcaster.SentNotifications[1].IsActive.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenAReplayedRowIsDelivered_AHandlerThatAlreadyCompletedDoesNotRunAgain()
    {
        // Arrange
        OutboxRelayService sut = CreateSut(new CapturingSystemNotificationBroadcaster());
        _failing.Fails = true;
        await SeedAsync(new TestRelayEvent("Partial"));
        await TickTimesAsync(sut, Options.MaxAttempts);
        await ReplayAsync();
        _failing.Fails = false;

        // Act
        await sut.TickForTest(Ct);

        // Assert
        _recording.ReceivedEvents.Count.ShouldBe(1);
        _failing.Handled.ShouldBe(1);
    }

    private OutboxRelayService CreateSut(ISystemNotificationBroadcaster broadcaster) =>
        new(
            _serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            Options,
            _clock,
            broadcaster,
            NullLogger<OutboxRelayService>.Instance);

    private async Task TickTimesAsync(OutboxRelayService sut, int ticks)
    {
        for (int tick = 0; tick < ticks; tick++)
        {
            await sut.TickForTest(Ct);
            _clock.Advance(Options.RetryMaxDelay);
        }
    }

    private async Task ReplayAsync()
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        await new OutboxDeadLetterCommands(dbContext, Options, NullLogger<OutboxDeadLetterCommands>.Instance).ReplayAsync(Ct);
    }

    private async Task<Guid> SeedAsync(IIntegrationEvent @event)
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        OutboxMessage message = OutboxMessage.Create(@event, Start.AddMinutes(-1));
        dbContext.Set<OutboxMessage>().Add(message);
        await dbContext.SaveChangesAsync(Ct);
        return message.Id;
    }

    private async Task SeedUnresolvableAsync()
    {
        Guid id = await SeedAsync(new TestRelayEvent("Renamed"));
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        await dbContext.Database.ExecuteSqlAsync(
            $"UPDATE outbox_messages SET type = 'Foundry.Removed.GoneEvent, Foundry.Removed' WHERE id = {id}",
            Ct);
    }

    private async Task<OutboxMessage> LoadAsync(Guid id)
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        return await dbContext.Set<OutboxMessage>().AsNoTracking().SingleAsync(m => m.Id == id, Ct);
    }

    private sealed class ThrowingBroadcaster : ISystemNotificationBroadcaster
    {
        public Task SendAsync(SystemNotification notification, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("SignalR is down.");
    }
}

[IntegrationEventHandlerIdentity("Test.SwitchableFailing")]
internal sealed class SwitchableFailingHandler : IIntegrationEventHandler<TestRelayEvent>
{
    public bool Fails { get; set; }

    public int Handled { get; private set; }

    public Task HandleAsync(TestRelayEvent @event, CancellationToken cancellationToken)
    {
        if (Fails)
        {
            throw new InvalidOperationException($"{@event.Name} failed.");
        }

        Handled++;
        return Task.CompletedTask;
    }
}
