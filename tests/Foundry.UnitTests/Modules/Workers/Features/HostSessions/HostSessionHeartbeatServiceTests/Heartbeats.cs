using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.HostSessions;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.HostSessions.HostSessionHeartbeatServiceTests;

public sealed class Heartbeats : IAsyncDisposable
{
    private static readonly DateTimeOffset StartedAt = new(2026, 12, 11, 8, 2, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly SteppingTimeProvider _time = new(StartedAt);

    public Heartbeats()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();

        ServiceCollection services = new();
        services.AddScoped<DbContext>(_ => CreateDbContext());
        _provider = services.BuildServiceProvider();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _provider.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task TheFirstTickOpensASessionAtNow()
    {
        // Arrange
        HostSessionHeartbeatService sut = BuildService();

        // Act
        await sut.TickForTest(Ct);

        // Assert
        HostSession session = (await ReadSessionsAsync()).ShouldHaveSingleItem();
        (session.StartedAt, session.LastSeenAt).ShouldBe((StartedAt, StartedAt));
    }

    [Fact]
    public async Task ALaterTickMovesLastSeenAtOfTheSameSession()
    {
        // Arrange
        HostSessionHeartbeatService sut = BuildService();
        await sut.TickForTest(Ct);
        _time.Advance(TimeSpan.FromMinutes(1));

        // Act
        await sut.TickForTest(Ct);

        // Assert
        HostSession session = (await ReadSessionsAsync()).ShouldHaveSingleItem();
        (session.StartedAt, session.LastSeenAt).ShouldBe((StartedAt, StartedAt.AddMinutes(1)));
    }

    [Fact]
    public async Task ANewProcessOpensANewSessionAndLeavesTheCrashedOneEndedAtItsLastHeartbeat()
    {
        // Arrange
        HostSessionHeartbeatService crashed = BuildService();
        await crashed.TickForTest(Ct);
        _time.Advance(TimeSpan.FromMinutes(1));
        await crashed.TickForTest(Ct);
        _time.Advance(TimeSpan.FromHours(14));
        HostSessionHeartbeatService next = BuildService();

        // Act
        await next.TickForTest(Ct);
        _time.Advance(TimeSpan.FromMinutes(1));
        await next.TickForTest(Ct);

        // Assert
        List<HostSession> sessions = await ReadSessionsAsync();
        sessions.Select(s => (s.StartedAt, s.LastSeenAt)).ShouldBe(
        [
            (StartedAt, StartedAt.AddMinutes(1)),
            (StartedAt.AddMinutes(1).AddHours(14), StartedAt.AddMinutes(2).AddHours(14)),
        ]);
    }

    [Fact]
    public async Task StoppingRecordsALastHeartbeat()
    {
        // Arrange
        HostSessionHeartbeatService sut = BuildService();
        await sut.TickForTest(Ct);
        _time.Advance(TimeSpan.FromSeconds(30));

        // Act
        await sut.StopAsync(Ct);

        // Assert
        HostSession session = (await ReadSessionsAsync()).ShouldHaveSingleItem();
        session.LastSeenAt.ShouldBe(StartedAt.AddSeconds(30));
    }

    [Fact]
    public async Task StoppingBeforeASessionOpenedRecordsNothing()
    {
        // Arrange
        HostSessionHeartbeatService sut = BuildService();

        // Act
        await sut.StopAsync(Ct);

        // Assert
        (await ReadSessionsAsync()).ShouldBeEmpty();
    }

    private FoundryDbContext CreateDbContext()
    {
        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;
        return new FoundryDbContext(options);
    }

    private HostSessionHeartbeatService BuildService() =>
        new(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _time,
            NullLogger<HostSessionHeartbeatService>.Instance);

    private async Task<List<HostSession>> ReadSessionsAsync()
    {
        await using FoundryDbContext db = CreateDbContext();
        List<HostSession> sessions = await db.Set<HostSession>().AsNoTracking().ToListAsync(Ct);
        return [.. sessions.OrderBy(s => s.StartedAt)];
    }

    private sealed class SteppingTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
