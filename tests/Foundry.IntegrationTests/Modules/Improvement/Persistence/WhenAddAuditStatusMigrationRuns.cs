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
/// The AddAuditStatus migration replaces an audit's result with its status, backfilled from the result, the end and the
/// run, and keeps the one-running-audit index. Runs locally against SQLite.
/// </summary>
public sealed class WhenAddAuditStatusMigrationRuns : IAsyncLifetime, IAsyncDisposable
{
    private const string PreviousMigrationId = "20261207083319_AddStateConcurrencyTokens";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"audit-status-migration-{Guid.NewGuid():N}.db");
    private SqliteConnection _connection = null!;
    private FoundryDbContext _dbContext = null!;

    private const string EmptyInput = "{}";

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
    [InlineData("completed", true, true, "completed")]
    [InlineData("failed", true, true, "failed")]
    [InlineData("failed", true, false, "failed")]
    [InlineData(null, false, false, "requested")]
    [InlineData(null, false, true, "running")]
    public async Task AStoredAuditGetsTheStatusItsResultEndAndRunImply(
        string? result,
        bool ended,
        bool hasRun,
        string expectedStatus)
    {
        // Arrange
        await InsertAuditAsync(result, ended, hasRun);

        // Act
        await _dbContext.Database.MigrateAsync(Ct);

        // Assert
        List<AuditRow> rows = await _dbContext.Database
            .SqlQuery<AuditRow>($"SELECT status AS Status, claimed_at AS ClaimedAt, run_started_at AS RunStartedAt FROM audits")
            .ToListAsync(Ct);
        AuditRow row = rows.ShouldHaveSingleItem();
        row.ShouldSatisfyAllConditions(
            () => row.Status.ShouldBe(expectedStatus),
            () => row.ClaimedAt.ShouldBeNull(),
            () => row.RunStartedAt.ShouldBeNull());
    }

    [Fact]
    public async Task ARunningAuditStillHoldsTheOnlyRunningSlot()
    {
        // Arrange
        await InsertAuditAsync(result: null, ended: false, hasRun: false);

        // Act
        await _dbContext.Database.MigrateAsync(Ct);

        // Assert
        await Should.ThrowAsync<SqliteException>(() => InsertAuditAsync(result: null, ended: false, hasRun: false, withResult: false));
    }

    [Theory]
    [InlineData("completed", true, true, "completed")]
    [InlineData("failed", true, true, "failed")]
    [InlineData(null, false, true, null)]
    public async Task RolledBack_AStoredAuditGetsItsResultBack(string? result, bool ended, bool hasRun, string? expectedResult)
    {
        // Arrange
        await InsertAuditAsync(result, ended, hasRun);
        await _dbContext.Database.MigrateAsync(Ct);

        // Act
        await _dbContext.GetService<IMigrator>().MigrateAsync(PreviousMigrationId, cancellationToken: Ct);

        // Assert
        List<string?> results = await _dbContext.Database
            .SqlQuery<string?>($"SELECT result AS Value FROM audits")
            .ToListAsync(Ct);
        results.ShouldHaveSingleItem().ShouldBe(expectedResult);
    }

    private async Task InsertAuditAsync(string? result, bool ended, bool hasRun, bool withResult = true)
    {
        Guid id = Guid.NewGuid();
        Guid packetId = Guid.NewGuid();
        Guid? runId = hasRun ? Guid.NewGuid() : null;
        string? endedAt = ended ? "2026-12-07T12:21:30.0000000+00:00" : null;

        if (withResult)
        {
            await _dbContext.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO audits (id, packet_id, input, started_at, worker_run_id, ended_at, result)
                VALUES ({id}, {packetId}, {EmptyInput}, '2026-12-07T12:12:30.0000000+00:00', {runId}, {endedAt}, {result})
                """,
                Ct);
            return;
        }

        await _dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO audits (id, packet_id, input, started_at, worker_run_id, ended_at)
            VALUES ({id}, {packetId}, {EmptyInput}, '2026-12-07T12:12:30.0000000+00:00', {runId}, {endedAt})
            """,
            Ct);
    }

    private sealed record AuditRow(string Status, string? ClaimedAt, string? RunStartedAt);
}
