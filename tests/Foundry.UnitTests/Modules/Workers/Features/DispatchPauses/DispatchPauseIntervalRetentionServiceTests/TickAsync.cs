using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Features.DispatchPauses;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.DispatchPauses.DispatchPauseIntervalRetentionServiceTests;

public sealed class TickAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DispatchPause _pause = DispatchPause.Create();
    private readonly DateTimeOffset _seededAt;
    private readonly SteppingTimeProvider _time;

    public TickAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();
        setup.Set<DispatchPause>().Add(_pause);
        setup.SaveChanges();

        // Intervals close at the time of the call, so the sweep's clock is placed relative to when they were seeded.
        _seededAt = DateTimeOffset.UtcNow;
        _time = new SteppingTimeProvider(_seededAt);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    private FoundryDbContext CreateDbContext()
    {
        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;
        return new FoundryDbContext(options);
    }

    private DispatchPauseIntervalRetentionService BuildService()
    {
        ServiceCollection services = new();
        services.AddScoped<DbContext>(_ => CreateDbContext());
        ServiceProvider provider = services.BuildServiceProvider();

        return new DispatchPauseIntervalRetentionService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            _time,
            NullLogger<DispatchPauseIntervalRetentionService>.Instance);
    }

    private async Task SeedClosedHostIntervalsAsync(int count)
    {
        await using FoundryDbContext db = CreateDbContext();
        DispatchPause pause = (await db.FindDispatchPauseAsync(TestContext.Current.CancellationToken)).ShouldNotBeNull();
        for (int i = 0; i < count; i++)
        {
            string host = $"host-{i}.example";
            pause.PauseHost(host, DateTimeOffset.UtcNow.AddDays(-1));
            pause.ClearHostPause(host);
        }

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task SeedOpenIntervalAsync(DateTimeOffset startedAt)
    {
        await using FoundryDbContext db = CreateDbContext();
        DispatchPause pause = (await db.FindDispatchPauseAsync(TestContext.Current.CancellationToken)).ShouldNotBeNull();
        pause.PausePackageProxy(startedAt);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<int> CountIntervalsAsync()
    {
        await using FoundryDbContext db = CreateDbContext();
        return await db.Set<DispatchPauseInterval>().CountAsync(TestContext.Current.CancellationToken);
    }

    private void AdvancePastRetention() =>
        _time.Advance(DispatchPauseIntervalRetentionService.RetentionPeriod + TimeSpan.FromMinutes(1));

    [Fact]
    public void RetentionPeriod_Is180Days()
    {
        DispatchPauseIntervalRetentionService.RetentionPeriod.ShouldBe(TimeSpan.FromDays(180));
    }

    [Fact]
    public async Task WhenAClosedIntervalEndedPastRetention_DeletesIt()
    {
        // Arrange
        await SeedClosedHostIntervalsAsync(1);
        AdvancePastRetention();
        DispatchPauseIntervalRetentionService sut = BuildService();

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        (await CountIntervalsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task WhenAClosedIntervalEndedWithinRetention_KeepsIt()
    {
        // Arrange
        await SeedClosedHostIntervalsAsync(1);
        _time.Advance(DispatchPauseIntervalRetentionService.RetentionPeriod - TimeSpan.FromMinutes(1));
        DispatchPauseIntervalRetentionService sut = BuildService();

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        (await CountIntervalsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task WhenAnOpenIntervalStartedPastRetention_KeepsIt()
    {
        // Arrange
        await SeedOpenIntervalAsync(_seededAt.AddDays(-400));
        AdvancePastRetention();
        DispatchPauseIntervalRetentionService sut = BuildService();

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        (await CountIntervalsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task WhenBatchIsFull_NextTickSweepsAgainImmediately()
    {
        // Arrange
        await SeedClosedHostIntervalsAsync(DispatchPauseIntervalRetentionService.DeleteBatchSize + 1);
        AdvancePastRetention();
        DispatchPauseIntervalRetentionService sut = BuildService();
        await sut.TickForTest(TestContext.Current.CancellationToken);
        int afterFirstTick = await CountIntervalsAsync();

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        int afterSecondTick = await CountIntervalsAsync();
        afterFirstTick.ShouldSatisfyAllConditions(
            () => afterFirstTick.ShouldBe(1),
            () => afterSecondTick.ShouldBe(0));
    }

    [Fact]
    public async Task WhenBatchIsUnderfull_NextTickWithinTheSweepIntervalSkips()
    {
        // Arrange
        AdvancePastRetention();
        DispatchPauseIntervalRetentionService sut = BuildService();
        await sut.TickForTest(TestContext.Current.CancellationToken);
        await SeedClosedHostIntervalsAsync(1);
        _time.Advance(DispatchPauseIntervalRetentionService.SweepInterval - TimeSpan.FromMinutes(1));

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        (await CountIntervalsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task WhenSweepIntervalHasElapsed_SweepsAgain()
    {
        // Arrange
        AdvancePastRetention();
        DispatchPauseIntervalRetentionService sut = BuildService();
        await sut.TickForTest(TestContext.Current.CancellationToken);
        await SeedClosedHostIntervalsAsync(1);
        _time.Advance(DispatchPauseIntervalRetentionService.SweepInterval);

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        (await CountIntervalsAsync()).ShouldBe(0);
    }

    private sealed class SteppingTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
