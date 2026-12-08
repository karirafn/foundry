using Foundry.Modules.Improvement.Domain.Audits;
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
/// The AddAuditSummaryAndFriction migration adds an audit's summary, friction and failed-during status without
/// backfilling, so an audit recorded before it reads with no summary, no friction and no failed-during status. Runs
/// locally against SQLite.
/// </summary>
public sealed class WhenAddAuditSummaryAndFrictionMigrationRuns : IAsyncLifetime, IAsyncDisposable
{
    private const string PreviousMigrationId = "20261207181053_AddDispatchPauseIntervals";

    private const string EmptyInput = """{"suggestions_json":"[]","repositories_json":"[]","track_record_json":null,"suggestion_ids":[],"repository_ids":[],"source_repository_id":null,"source_unavailable_reason":"repository_unset"}""";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"audit-summary-migration-{Guid.NewGuid():N}.db");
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

    [Theory]
    [InlineData("completed")]
    [InlineData("failed")]
    public async Task AStoredAuditReadsWithNoSummaryNoFrictionAndNoFailedDuringStatus(string status)
    {
        // Arrange
        Guid id = await InsertEndedAuditAsync(status);

        // Act
        await _dbContext.Database.MigrateAsync(Ct);

        // Assert
        Audit audit = await _dbContext.Set<Audit>().AsNoTracking().SingleAsync(a => a.Id == AuditId.From(id), Ct);
        audit.ShouldSatisfyAllConditions(
            () => audit.Summary.ShouldBeNull(),
            () => audit.Friction.ShouldBeEmpty(),
            () => audit.FailedDuring.ShouldBeNull());
    }

    [Fact]
    public async Task RolledBack_DropsTheThreeColumns()
    {
        // Arrange
        await _dbContext.Database.MigrateAsync(Ct);

        // Act
        await _dbContext.GetService<IMigrator>().MigrateAsync(PreviousMigrationId, cancellationToken: Ct);

        // Assert
        List<string> columns = await _dbContext.Database
            .SqlQuery<string>($"SELECT name AS Value FROM pragma_table_info('audits')")
            .ToListAsync(Ct);
        columns.ShouldSatisfyAllConditions(
            () => columns.ShouldNotContain("summary"),
            () => columns.ShouldNotContain("friction"),
            () => columns.ShouldNotContain("failed_during"));
    }

    private async Task<Guid> InsertEndedAuditAsync(string status)
    {
        Guid id = Guid.NewGuid();
        Guid packetId = Guid.NewGuid();
        Guid runId = Guid.NewGuid();

        await _dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO audits (id, packet_id, input, started_at, worker_run_id, ended_at, status)
            VALUES ({id}, {packetId}, {EmptyInput}, '2026-12-07T12:12:30.0000000+00:00', {runId},
                    '2026-12-07T12:21:30.0000000+00:00', {status})
            """,
            Ct);
        return id;
    }
}
