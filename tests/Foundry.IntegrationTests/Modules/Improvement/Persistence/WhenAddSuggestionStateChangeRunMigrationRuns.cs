using Foundry.WebApi.Persistence;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Improvement.Persistence;

/// <summary>
/// The AddSuggestionStateChangeRun migration adds the run a state change was caused by without backfilling, so a change
/// stored before it keeps no run. Runs locally against SQLite.
/// </summary>
public sealed class WhenAddSuggestionStateChangeRunMigrationRuns : IAsyncLifetime, IAsyncDisposable
{
    private const string PreviousMigrationId = "20261208081551_AddAuditSummaryAndFriction";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"state-change-run-migration-{Guid.NewGuid():N}.db");
    private SqliteConnection _connection = null!;
    private FoundryDbContext _dbContext = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    async ValueTask IAsyncLifetime.InitializeAsync()
    {
        _connection = new SqliteConnection($"Data Source={_dbPath}");
        await _connection.OpenAsync();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection, o => o.MigrationsAssembly("Foundry.WebApi"))
            .Options;

        _dbContext = new FoundryDbContext(options, DataProtectionProvider.Create("migration-test"));

        await _dbContext.Database.MigrateAsync(PreviousMigrationId, Ct);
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
    public async Task AStoredStateChangeKeepsNoRun()
    {
        // Arrange
        Guid changeId = await InsertWithdrawnSuggestionAsync();

        // Act
        await _dbContext.Database.MigrateAsync(Ct);

        // Assert
        List<Guid?> runs = await _dbContext.Database
            .SqlQuery<Guid?>($"SELECT worker_run_id AS Value FROM suggestion_state_changes WHERE id = {changeId}")
            .ToListAsync(Ct);
        runs.ShouldHaveSingleItem().ShouldBeNull();
    }

    [Fact]
    public async Task RolledBack_DropsTheColumnAndBothIndexes()
    {
        // Arrange
        await _dbContext.Database.MigrateAsync(Ct);

        // Act
        await _dbContext.GetService<IMigrator>().MigrateAsync(PreviousMigrationId, cancellationToken: Ct);

        // Assert
        List<string> columns = await _dbContext.Database
            .SqlQuery<string>($"SELECT name AS Value FROM pragma_table_info('suggestion_state_changes')")
            .ToListAsync(Ct);
        List<string> indexes = await _dbContext.Database
            .SqlQuery<string>($"SELECT name AS Value FROM sqlite_master WHERE type = 'index' AND name LIKE '%worker_run_id'")
            .ToListAsync(Ct);
        columns.ShouldSatisfyAllConditions(
            () => columns.ShouldNotContain("worker_run_id"),
            () => indexes.ShouldNotContain("IX_suggestion_state_changes_worker_run_id"),
            () => indexes.ShouldNotContain("IX_suggestion_sightings_worker_run_id"));
    }

    private async Task<Guid> InsertWithdrawnSuggestionAsync()
    {
        Guid suggestionId = Guid.NewGuid();
        Guid changeId = Guid.NewGuid();

        await _dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO suggestions (id, title, summary, change, acceptance_criteria, type, benefit, effort, confidence, state,
                                     state_changed_at, re_raised, uncited_retrospective_verdicts, created_at)
            VALUES ({suggestionId}, 'Title', 'Summary', 'Change', '[]', 'feature', 4, 'S', 'medium', 'withdrawn',
                    '2026-12-07T12:21:30.0000000+00:00', 0, 0, '2026-12-01T09:00:00.0000000+00:00')
            """,
            Ct);
        await _dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO suggestion_state_changes (id, suggestion_id, from_state, to_state, changed_at, reason)
            VALUES ({changeId}, {suggestionId}, 'open', 'withdrawn', '2026-12-07T12:21:30.0000000+00:00', 'resolved: e1')
            """,
            Ct);
        return changeId;
    }
}
