using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Polling;
using Foundry.Modules.Monitoring.Features.Webhooks.MissedChanges;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Webhooks.MissedChanges.MissedWebhookChangeRetentionServiceTests;

public sealed class TickAsync : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly SteppingTimeProvider _time = new(Now);
    private MonitoredRepositoryId? _repositoryId;

    public TickAsync()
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

    [Fact]
    public async Task WhenAMissedChangeIsPastRetention_DeletesIt()
    {
        // Arrange
        await SeedMissedChangesAsync(1, Now - MissedWebhookChangeRetentionService.RetentionPeriod - TimeSpan.FromMinutes(1));
        MissedWebhookChangeRetentionService sut = BuildService();

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        (await CountMissedChangesAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task WhenAMissedChangeIsWithinRetention_KeepsIt()
    {
        // Arrange
        await SeedMissedChangesAsync(1, Now - MissedWebhookChangeRetentionService.RetentionPeriod + TimeSpan.FromMinutes(1));
        MissedWebhookChangeRetentionService sut = BuildService();

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        (await CountMissedChangesAsync()).ShouldBe(1);
    }

    [Fact]
    public void RetentionIsNinetyDays()
    {
        // Assert
        MissedWebhookChangeRetentionService.RetentionPeriod.ShouldBe(TimeSpan.FromDays(90));
    }

    [Fact]
    public async Task WhenBatchIsFull_DeletesOneBatchAndTheNextTickSweepsAgainImmediately()
    {
        // Arrange
        await SeedExpiredMissedChangesAsync(MissedWebhookChangeRetentionService.DeleteBatchSize + 1);
        MissedWebhookChangeRetentionService sut = BuildService();
        await sut.TickForTest(TestContext.Current.CancellationToken);
        int afterFirstTick = await CountMissedChangesAsync();

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        int afterSecondTick = await CountMissedChangesAsync();
        afterFirstTick.ShouldSatisfyAllConditions(
            () => afterFirstTick.ShouldBe(1),
            () => afterSecondTick.ShouldBe(0));
    }

    [Fact]
    public async Task WhenBatchIsUnderfull_NextTickWithinTheSweepIntervalSkips()
    {
        // Arrange
        MissedWebhookChangeRetentionService sut = BuildService();
        await sut.TickForTest(TestContext.Current.CancellationToken);
        await SeedExpiredMissedChangesAsync(1);
        _time.Advance(MissedWebhookChangeRetentionService.SweepInterval - TimeSpan.FromMinutes(1));

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        (await CountMissedChangesAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task WhenSweepIntervalHasElapsed_SweepsAgain()
    {
        // Arrange
        MissedWebhookChangeRetentionService sut = BuildService();
        await sut.TickForTest(TestContext.Current.CancellationToken);
        await SeedExpiredMissedChangesAsync(1);
        _time.Advance(MissedWebhookChangeRetentionService.SweepInterval);

        // Act
        await sut.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        (await CountMissedChangesAsync()).ShouldBe(0);
    }

    private FoundryDbContext CreateDbContext()
    {
        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;
        return new FoundryDbContext(options);
    }

    private MissedWebhookChangeRetentionService BuildService()
    {
        ServiceCollection services = new();
        services.AddScoped<DbContext>(_ => CreateDbContext());
        ServiceProvider provider = services.BuildServiceProvider();

        return new MissedWebhookChangeRetentionService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            _time,
            NullLogger<MissedWebhookChangeRetentionService>.Instance);
    }

    private Task SeedExpiredMissedChangesAsync(int count) =>
        SeedMissedChangesAsync(count, Now - MissedWebhookChangeRetentionService.RetentionPeriod - TimeSpan.FromDays(1));

    private async Task SeedMissedChangesAsync(int count, DateTimeOffset detectedAt)
    {
        await using FoundryDbContext db = CreateDbContext();
        if (_repositoryId is null)
        {
            MonitoredRepository repo = MonitoredRepository.Create(
                RepositorySlug.Create("owner/repo").ValueOrThrow(),
                "github.com",
                null).ValueOrThrow();
            db.Set<MonitoredRepository>().Add(repo);
            _repositoryId = repo.Id;
        }

        for (int i = 0; i < count; i++)
        {
            db.Set<MissedWebhookChange>().Add(MissedWebhookChange.Record(_repositoryId.Value, PollChanges.Review, detectedAt));
        }

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<int> CountMissedChangesAsync()
    {
        await using FoundryDbContext db = CreateDbContext();
        return await db.Set<MissedWebhookChange>().CountAsync(TestContext.Current.CancellationToken);
    }

    private sealed class SteppingTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
