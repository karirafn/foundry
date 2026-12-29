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

public sealed class Backoff : IAsyncDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly FailingNamesProcessor _processor = new();
    private readonly ServiceProvider _serviceProvider;
    private readonly RelayClock _clock = new(Start);

    public Backoff()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        ServiceCollection services = new();
        services.AddScoped<IntegrationEventCollector>();
        services.AddScoped<OutboxSaveChangesInterceptor>();
        services.AddScoped<IIntegrationEventProcessor>(_ => _processor);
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

    public async ValueTask DisposeAsync()
    {
        await _serviceProvider.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private OutboxRelayService CreateSut(OutboxOptions? options = null) =>
        new(
            _serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            options ?? new OutboxOptions(),
            _clock,
            new CapturingSystemNotificationBroadcaster(),
            NullLogger<OutboxRelayService>.Instance);

    private async Task<OutboxMessage> SeedAsync(string name, DateTimeOffset occurredAt)
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        OutboxMessage message = OutboxMessage.Create(new TestRelayEvent(name), occurredAt);
        dbContext.Set<OutboxMessage>().Add(message);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return message;
    }

    private async Task<OutboxMessage> LoadAsync(Guid id)
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        return await dbContext.Set<OutboxMessage>()
            .AsNoTracking()
            .SingleAsync(m => m.Id == id, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhenDeliveryFailed_NextAttemptAtIsStoredFiveSecondsLater()
    {
        // Arrange
        _processor.Failing.Add("Flaky");
        OutboxMessage message = await SeedAsync("Flaky", Start.AddMinutes(-1));
        OutboxRelayService sut = CreateSut();

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        OutboxMessage stored = await LoadAsync(message.Id);
        stored.NextAttemptAt.ShouldBe(Start.AddSeconds(5));
    }

    [Fact]
    public async Task WhenFailedMessageIsNotYetDue_ItIsNotTriedAgain()
    {
        // Arrange
        _processor.Failing.Add("Flaky");
        await SeedAsync("Flaky", Start.AddMinutes(-1));
        OutboxRelayService sut = CreateSut();
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Act
        _clock.Advance(TimeSpan.FromSeconds(4));
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        _processor.Calls.ShouldBe(["Flaky"]);
    }

    [Fact]
    public async Task WhenFailedMessageBecomesDue_ItIsTriedAgain()
    {
        // Arrange
        _processor.Failing.Add("Flaky");
        await SeedAsync("Flaky", Start.AddMinutes(-1));
        OutboxRelayService sut = CreateSut();
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Act
        _clock.Advance(TimeSpan.FromSeconds(5));
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        _processor.Calls.ShouldBe(["Flaky", "Flaky"]);
    }

    [Fact]
    public async Task WhenTheRelayRestarts_TheStoredWaitIsKept()
    {
        // Arrange
        _processor.Failing.Add("Flaky");
        await SeedAsync("Flaky", Start.AddMinutes(-1));
        await CreateSut().TickForTest(TestContext.Current.CancellationToken);
        OutboxRelayService restarted = CreateSut();

        // Act
        _clock.Advance(TimeSpan.FromSeconds(2));
        await restarted.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        _processor.Calls.ShouldBe(["Flaky"]);
    }

    [Fact]
    public async Task WhenAMessageWaits_ItTakesNoPlaceInTheBatchAndLaterEventsAreDelivered()
    {
        // Arrange
        _processor.Failing.Add("Flaky");
        await SeedAsync("Flaky", Start.AddMinutes(-2));
        OutboxRelayService sut = CreateSut(new OutboxOptions { BatchSize = 1 });
        await sut.TickForTest(TestContext.Current.CancellationToken);
        OutboxMessage later = await SeedAsync("Later", Start.AddMinutes(-1));

        // Act
        _clock.Advance(TimeSpan.FromSeconds(2));
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        (await LoadAsync(later.Id)).ProcessedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenAMessageCanNeverSucceed_ItFollowsTheSameSchedule()
    {
        // Arrange
        OutboxMessage message = await SeedAsync("Dummy", Start.AddMinutes(-1));
        await using (AsyncServiceScope scope = _serviceProvider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<FoundryDbContext>().Database.ExecuteSqlAsync(
                $"UPDATE outbox_messages SET type = 'NonExistent.Type, BadAssembly' WHERE id = {message.Id}",
                TestContext.Current.CancellationToken);
        }

        OutboxRelayService sut = CreateSut();
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Act
        _clock.Advance(TimeSpan.FromSeconds(4));
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        OutboxMessage stored = await LoadAsync(message.Id);
        stored.ShouldSatisfyAllConditions(
            () => stored.Attempts.ShouldBe(1),
            () => stored.NextAttemptAt.ShouldBe(Start.AddSeconds(5)));
    }

    [Fact]
    public async Task WhenEveryAttemptFails_TheTenthAttemptIsMadeAboutTwentyMinutesAfterTheFirst()
    {
        // Arrange
        _processor.Failing.Add("Poison");
        OutboxMessage message = await SeedAsync("Poison", Start.AddMinutes(-1));
        OutboxRelayService sut = CreateSut();
        await TickEveryTwoSecondsUntilAsync(sut, Start.AddMinutes(20));
        int attemptsAtTwentyMinutes = (await LoadAsync(message.Id)).Attempts;

        // Act
        await TickEveryTwoSecondsUntilAsync(sut, Start.AddMinutes(21));

        // Assert
        OutboxMessage stored = await LoadAsync(message.Id);
        stored.ShouldSatisfyAllConditions(
            () => attemptsAtTwentyMinutes.ShouldBe(9),
            () => stored.Attempts.ShouldBe(10),
            () => stored.ProcessedAt.ShouldBeNull());
    }

    private async Task TickEveryTwoSecondsUntilAsync(OutboxRelayService sut, DateTimeOffset until)
    {
        while (_clock.GetUtcNow() < until)
        {
            await sut.TickForTest(TestContext.Current.CancellationToken);
            _clock.Advance(TimeSpan.FromSeconds(2));
        }
    }

    private sealed class FailingNamesProcessor : IIntegrationEventProcessor
    {
        public HashSet<string> Failing { get; } = [];

        public List<string> Calls { get; } = [];

        public Task ProcessAsync(Guid eventId, IIntegrationEvent @event, CancellationToken cancellationToken)
        {
            string name = ((TestRelayEvent)@event).Name;
            Calls.Add(name);

            return Failing.Contains(name)
                ? throw new InvalidOperationException($"{name} failed.")
                : Task.CompletedTask;
        }
    }
}
