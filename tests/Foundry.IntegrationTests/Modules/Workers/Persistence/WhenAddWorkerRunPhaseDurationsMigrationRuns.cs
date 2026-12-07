using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.WebApi.Persistence;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Workers.Persistence;

/// <summary>
/// The AddWorkerRunPhaseDurations migration adds the prepare_ms and dependency_scan_ms columns to <c>worker_runs</c>
/// without back-filling a stored run. Runs locally against SQLite.
/// </summary>
public sealed class WhenAddWorkerRunPhaseDurationsMigrationRuns : IAsyncLifetime, IAsyncDisposable
{
    private const string PreviousMigrationId = "20261207083319_AddStateConcurrencyTokens";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"run-phase-durations-migration-{Guid.NewGuid():N}.db");
    private SqliteConnection _connection = null!;
    private FoundryDbContext _dbContext = null!;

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
        SqliteConnection.ClearAllPools();

        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }

    [Fact]
    public async Task AStoredCompletedRunReadsItsDurationsAndPhaseTimesAsUnknown()
    {
        // Arrange
        await _dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO worker_runs (id, issue_id, subject_kind, created_at, state, role, exit_code, completed_at)
            VALUES ({Guid.NewGuid()}, {Guid.NewGuid()}, 'claimed_issue', '2026-11-20T10:00:00.0000000+00:00', 'completed', 'implement', 0, '2026-11-20T11:00:00.0000000+00:00')
            """,
            TestContext.Current.CancellationToken);

        // Act
        await _dbContext.Database.MigrateAsync(TestContext.Current.CancellationToken);

        // Assert
        CompletedRun run = (CompletedRun)await _dbContext.Set<WorkerRun>().AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        run.ShouldSatisfyAllConditions(
            () => run.PrepareMs.ShouldBeNull(),
            () => run.DependencyScanMs.ShouldBeNull(),
            () => run.StartAttemptedAt.ShouldBeNull(),
            () => run.StartedAt.ShouldBeNull(),
            () => run.ExitedAt.ShouldBeNull(),
            () => run.PublishedAt.ShouldBeNull());
    }
}
