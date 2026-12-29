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

public sealed class StoredError : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ThrowingProcessor _processor = new();
    private readonly ServiceProvider _serviceProvider;

    public StoredError()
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

    private async Task<string?> StoredErrorAfterOneTickAsync(Exception thrown)
    {
        _processor.ToThrow = thrown;
        DateTimeOffset now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

        await using (AsyncServiceScope seedScope = _serviceProvider.CreateAsyncScope())
        {
            FoundryDbContext seedContext = seedScope.ServiceProvider.GetRequiredService<FoundryDbContext>();
            seedContext.Set<OutboxMessage>().Add(OutboxMessage.Create(new TestRelayEvent("Throws"), now.AddMinutes(-1)));
            await seedContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        OutboxRelayService sut = new(
            _serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            new OutboxOptions(),
            new RelayClock(now),
            new CapturingSystemNotificationBroadcaster(),
            NullLogger<OutboxRelayService>.Instance);
        await sut.TickForTest(TestContext.Current.CancellationToken);

        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        OutboxMessage stored = await scope.ServiceProvider.GetRequiredService<FoundryDbContext>()
            .Set<OutboxMessage>()
            .SingleAsync(TestContext.Current.CancellationToken);
        return stored.Error;
    }

    [Fact]
    public async Task WhenHandlerThrowsWithInnerExceptions_StoresEachMessageWithItsTypeOutermostFirst()
    {
        // Arrange
        Exception thrown = new InvalidOperationException(
            "An error occurred while saving the entity changes. See the inner exception for details.",
            new ArgumentException("UNIQUE constraint failed: issues.issue_number", new TimeoutException("Locked.")));

        // Act
        string? error = await StoredErrorAfterOneTickAsync(thrown);

        // Assert
        error.ShouldBe(
            "InvalidOperationException: An error occurred while saving the entity changes. See the inner exception for details."
            + " ---> ArgumentException: UNIQUE constraint failed: issues.issue_number"
            + " ---> TimeoutException: Locked.");
    }

    [Fact]
    public async Task WhenHandlerThrowsAnAggregateException_StoresEveryInnerExceptionDepthFirst()
    {
        // Arrange
        Exception thrown = new AggregateException(
            "Several failed.",
            new InvalidOperationException("First.", new TimeoutException("First cause.")),
            new ArgumentException("Second."));

        // Act
        string? error = await StoredErrorAfterOneTickAsync(thrown);

        // Assert
        error.ShouldBe(
            $"AggregateException: {thrown.Message}"
            + " ---> InvalidOperationException: First."
            + " ---> TimeoutException: First cause."
            + " ---> ArgumentException: Second.");
    }

    [Fact]
    public async Task WhenAnExceptionHasNoMessage_StoresItsTypeName()
    {
        // Arrange
        Exception thrown = new InvalidOperationException("Outer.", new TimeoutException(" "));

        // Act
        string? error = await StoredErrorAfterOneTickAsync(thrown);

        // Assert
        error.ShouldBe("InvalidOperationException: Outer. ---> TimeoutException");
    }

    [Fact]
    public async Task WhenTheChainExceedsTheLimit_TheEndIsCut()
    {
        // Arrange
        Exception thrown = new InvalidOperationException(new string('a', 1500), new TimeoutException(new string('b', 1500)));

        // Act
        string? error = await StoredErrorAfterOneTickAsync(thrown);

        // Assert
        error.ShouldNotBeNull();
        error.ShouldSatisfyAllConditions(
            () => error.Length.ShouldBe(2000),
            () => error.ShouldStartWith("InvalidOperationException: aaa"),
            () => error.ShouldEndWith("bbb"));
    }

    private sealed class ThrowingProcessor : IIntegrationEventProcessor
    {
        public Exception ToThrow { get; set; } = new InvalidOperationException("Unset.");

        public Task ProcessAsync(Guid eventId, IIntegrationEvent @event, CancellationToken cancellationToken) =>
            throw ToThrow;
    }
}
