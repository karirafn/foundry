using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.DispatchPauses;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.DispatchPauses.DispatchPauseDbContextExtensionsTests;

public sealed class FindDispatchPauseAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;

    public FindDispatchPauseAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();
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

    private async Task SeedPausedAsync()
    {
        await using FoundryDbContext seedDb = CreateDbContext();
        DispatchPause pause = DispatchPause.Create();
        pause.PauseDispatch();
        seedDb.Set<DispatchPause>().Add(pause);
        await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhenRowExists_ReturnsItTrackedByItsKey()
    {
        // Arrange
        await SeedPausedAsync();
        await using FoundryDbContext dbContext = CreateDbContext();

        // Act
        DispatchPause? result = await dbContext.FindDispatchPauseAsync(TestContext.Current.CancellationToken);

        // Assert
        DispatchPause pause = result.ShouldNotBeNull();
        pause.ShouldSatisfyAllConditions(
            () => pause.Id.ShouldBe(DispatchPauseId.Default),
            () => pause.IsDispatchPaused.ShouldBeTrue(),
            () => dbContext.Entry(pause).State.ShouldBe(EntityState.Unchanged));
    }

    [Fact]
    public async Task WhenIntervalsExist_LoadsOnlyTheOpenOnes()
    {
        // Arrange
        await using (FoundryDbContext seedDb = CreateDbContext())
        {
            DispatchPause seeded = DispatchPause.Create();
            seeded.PauseHost("gitlab.com", DateTimeOffset.UtcNow.AddMinutes(-5));
            seeded.ClearHostPause("gitlab.com");
            seeded.PausePackageProxy(DateTimeOffset.UtcNow.AddMinutes(-1));
            seedDb.Set<DispatchPause>().Add(seeded);
            await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using FoundryDbContext dbContext = CreateDbContext();

        // Act
        DispatchPause? result = await dbContext.FindDispatchPauseAsync(TestContext.Current.CancellationToken);

        // Assert
        result.ShouldNotBeNull().Intervals.ShouldHaveSingleItem().Reason.ShouldBe(DispatchPauseReason.PackageProxy);
    }

    [Fact]
    public async Task WhenAPauseIsAddedOnTheLoadedRow_SavingStoresItsInterval()
    {
        // Arrange
        await SeedPausedAsync();
        DateTimeOffset pausedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await using (FoundryDbContext dbContext = CreateDbContext())
        {
            DispatchPause pause = (await dbContext.FindDispatchPauseAsync(TestContext.Current.CancellationToken)).ShouldNotBeNull();

            // Act
            pause.PauseHost("gitlab.com", pausedAt);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Assert
        await using FoundryDbContext assertDb = CreateDbContext();
        DispatchPauseInterval[] intervals = await assertDb.Set<DispatchPauseInterval>()
            .Where(i => i.Reason == DispatchPauseReason.Host)
            .ToArrayAsync(TestContext.Current.CancellationToken);
        intervals.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            i => i.Host.ShouldBe("gitlab.com"),
            i => i.StartedAt.ShouldBe(pausedAt),
            i => i.EndedAt.ShouldBeNull());
    }

    [Fact]
    public async Task WhenResumeAllRunsOnTheLoadedRow_SavingClosesEveryOpenIntervalAtOneInstant()
    {
        // Arrange
        await using (FoundryDbContext seedDb = CreateDbContext())
        {
            DispatchPause seeded = DispatchPause.Create();
            seeded.PauseDispatch();
            seeded.PauseHost("gitlab.com", DateTimeOffset.UtcNow.AddMinutes(-5));
            seeded.PausePackageProxy(DateTimeOffset.UtcNow.AddMinutes(-1));
            seedDb.Set<DispatchPause>().Add(seeded);
            await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (FoundryDbContext dbContext = CreateDbContext())
        {
            DispatchPause pause = (await dbContext.FindDispatchPauseAsync(TestContext.Current.CancellationToken)).ShouldNotBeNull();

            // Act
            pause.ResumeAllDispatch();
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Assert
        await using FoundryDbContext assertDb = CreateDbContext();
        List<DateTimeOffset?> endedAt = await assertDb.Set<DispatchPauseInterval>()
            .Select(i => i.EndedAt)
            .ToListAsync(TestContext.Current.CancellationToken);
        endedAt.Count.ShouldBe(3);
        endedAt.Distinct().ShouldHaveSingleItem().ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenAPauseFromBeforeRecordingIsCleared_SavesWithoutAnInterval()
    {
        // Arrange
        await using (FoundryDbContext seedDb = CreateDbContext())
        {
            DispatchPause seeded = DispatchPause.Create();
            seeded.PauseHost("gitlab.com", DateTimeOffset.UtcNow.AddMinutes(-5));
            seeded.PausePackageProxy(DateTimeOffset.UtcNow.AddMinutes(-5));
            seeded.SetUsageLimitResetsAt(DateTimeOffset.UtcNow.AddHours(1));
            seedDb.Set<DispatchPause>().Add(seeded);
            await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);

            // A row paused before interval recording shipped has its pauses but no intervals.
            await seedDb.Set<DispatchPauseInterval>().ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        }

        await using (FoundryDbContext dbContext = CreateDbContext())
        {
            DispatchPause pause = (await dbContext.FindDispatchPauseAsync(TestContext.Current.CancellationToken)).ShouldNotBeNull();

            // Act
            pause.ClearHostPause("gitlab.com").ShouldBeTrue();
            pause.ClearPackageProxyPause().ShouldBeTrue();
            pause.ClearUsageLimitPause();
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Assert
        await using FoundryDbContext assertDb = CreateDbContext();
        DispatchPause reloaded = (await assertDb.FindDispatchPauseAsync(TestContext.Current.CancellationToken)).ShouldNotBeNull();
        reloaded.ShouldSatisfyAllConditions(
            () => reloaded.HostPauses.ShouldBeEmpty(),
            () => reloaded.PackageProxyPause.ShouldBeNull(),
            () => reloaded.UsageLimitResetsAt.ShouldBeNull());
        (await assertDb.Set<DispatchPauseInterval>().CountAsync(TestContext.Current.CancellationToken)).ShouldBe(0);
    }

    [Fact]
    public async Task NoTracking_WhenRowExists_ReturnsItUntracked()
    {
        // Arrange
        await SeedPausedAsync();
        await using FoundryDbContext dbContext = CreateDbContext();

        // Act
        DispatchPause? result = await dbContext.FindDispatchPauseNoTrackingAsync(TestContext.Current.CancellationToken);

        // Assert
        DispatchPause pause = result.ShouldNotBeNull();
        dbContext.Entry(pause).State.ShouldBe(EntityState.Detached);
    }

    [Fact]
    public async Task WhenNoRowExists_ReturnsNull()
    {
        // Arrange
        await using FoundryDbContext dbContext = CreateDbContext();

        // Act
        DispatchPause? result = await dbContext.FindDispatchPauseAsync(TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeNull();
    }
}
