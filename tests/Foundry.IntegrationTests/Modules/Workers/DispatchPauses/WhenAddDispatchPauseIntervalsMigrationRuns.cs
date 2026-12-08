using System.Globalization;

using Foundry.Modules.Workers.Domain.Entities;
using Foundry.WebApi.Persistence;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Workers.DispatchPauses;

/// <summary>
/// Runs the AddDispatchPauseIntervals migration over a dispatch pause row a running Foundry already holds, so readers can
/// tell where interval recording began and the row's pause state is left as it was.
/// </summary>
public sealed class WhenAddDispatchPauseIntervalsMigrationRuns : IAsyncLifetime, IAsyncDisposable
{
    private const string PreviousMigrationId = "20261207152825_AddWorkerRunPhaseDurations";
    private const string TargetMigrationId = "20261207181053_AddDispatchPauseIntervals";
    private const string DispatchPauseId = "00000000-0000-0000-0000-000000000001";

    private readonly string _dbPath;
    private SqliteConnection _connection = null!;
    private FoundryDbContext _dbContext = null!;

    public WhenAddDispatchPauseIntervalsMigrationRuns()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"dispatch-pause-intervals-migration-{Guid.NewGuid():N}.db");
    }

    async ValueTask IAsyncLifetime.InitializeAsync()
    {
        _connection = new SqliteConnection($"Data Source={_dbPath}");
        await _connection.OpenAsync();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection, o => o.MigrationsAssembly("Foundry.WebApi"))
            .Options;

        _dbContext = new FoundryDbContext(options, DataProtectionProvider.Create("migration-test"));

        await _dbContext.Database.MigrateAsync(PreviousMigrationId, TestContext.Current.CancellationToken);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();

        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }

    [Fact]
    public async Task ExistingRow_RecordsIntervalsSinceTheMigrationTime()
    {
        // Arrange
        await InsertPausedRowAsync();
        DateTimeOffset before = TruncateToSeconds(DateTimeOffset.UtcNow);

        // Act
        await _dbContext.Database.MigrateAsync(TargetMigrationId, TestContext.Current.CancellationToken);

        // Assert
        DispatchPause pause = await _dbContext.Set<DispatchPause>().AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        pause.ShouldSatisfyAllConditions(
            () => pause.IntervalsRecordedSince.ShouldBeInRange(before, DateTimeOffset.UtcNow),
            () => pause.IsDispatchPaused.ShouldBeTrue());
    }

    [Fact]
    public async Task ExistingRow_GetsNoIntervalForAPauseAlreadyActive()
    {
        // Arrange
        await InsertPausedRowAsync();

        // Act
        await _dbContext.Database.MigrateAsync(TargetMigrationId, TestContext.Current.CancellationToken);

        // Assert
        (await _dbContext.Set<DispatchPauseInterval>().CountAsync(TestContext.Current.CancellationToken)).ShouldBe(0);
    }

    private async Task InsertPausedRowAsync()
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText =
            "INSERT INTO dispatch_pause (id, usage_limit_resets_at, is_dispatch_paused, host_pauses, package_proxy_pause, updated_at) "
            + "VALUES ($id, NULL, 1, '[]', NULL, $updatedAt);";
        command.Parameters.AddWithValue("$id", DispatchPauseId);
        command.Parameters.AddWithValue(
            "$updatedAt",
            DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static DateTimeOffset TruncateToSeconds(DateTimeOffset value) =>
        new(value.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
}
