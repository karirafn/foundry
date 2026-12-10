using Foundry.WebApi.Persistence;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Monitoring.Persistence;

/// <summary>
/// The AddPackageSourceUnreachableSince migration renames the stored package source violation key from
/// <c>package-source-unreachable:</c> to <c>package-source-unreadable:</c>, leaving every other rule as it was, and adds
/// the probe row's Unreachable columns. Runs locally against SQLite.
/// </summary>
public sealed class WhenAddPackageSourceUnreachableSinceMigrationRuns : IAsyncLifetime, IAsyncDisposable
{
    private const string PreviousMigrationId = "20261210095858_AddAuditFailureReason";

    private const string OldEligibility =
        """{"$type":"ineligible","Violations":[{"Rule":"cannot-push:owner/repo"},{"Rule":"package-source-unreachable:https://feed.example/v3/index.json"}]}""";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"package-source-unreachable-since-migration-{Guid.NewGuid():N}.db");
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
    public async Task AStoredUnreachableViolationIsRewrittenToUnreadable()
    {
        // Arrange
        Guid id = await InsertRepositoryAsync(OldEligibility);

        // Act
        await _dbContext.Database.MigrateAsync(Ct);

        // Assert
        string eligibility = await EligibilityOfAsync(id);
        eligibility.ShouldBe(
            """{"$type":"ineligible","Violations":[{"Rule":"cannot-push:owner/repo"},{"Rule":"package-source-unreadable:https://feed.example/v3/index.json"}]}""");
    }

    [Fact]
    public async Task AddsTheUnreachableColumnsToProbeRows()
    {
        // Act
        await _dbContext.Database.MigrateAsync(Ct);

        // Assert
        List<string> columns = await _dbContext.Database
            .SqlQuery<string>($"SELECT name AS Value FROM pragma_table_info('package_source_probes')")
            .ToListAsync(Ct);
        columns.ShouldSatisfyAllConditions(
            () => columns.ShouldContain("unreachable_since"),
            () => columns.ShouldContain("unreachable_reason"));
    }

    [Fact]
    public async Task RolledBack_RestoresTheUnreachableViolationKey()
    {
        // Arrange
        Guid id = await InsertRepositoryAsync(OldEligibility);
        await _dbContext.Database.MigrateAsync(Ct);

        // Act
        await _dbContext.GetService<IMigrator>().MigrateAsync(PreviousMigrationId, cancellationToken: Ct);

        // Assert
        (await EligibilityOfAsync(id)).ShouldBe(OldEligibility);
    }

    private async Task<Guid> InsertRepositoryAsync(string eligibility)
    {
        Guid id = Guid.NewGuid();
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText =
            "INSERT INTO monitored_repositories (id, slug, host, is_active, position, apply_branch_rules, webhook_hook_id, eligibility) " +
            "VALUES ($id, 'owner/repo', 'gitlab.com', 1, 0, 0, $hookId, $eligibility);";
        command.Parameters.AddWithValue("$id", id.ToString());
        command.Parameters.AddWithValue("$hookId", Guid.NewGuid().ToString("N"));
        command.Parameters.AddWithValue("$eligibility", eligibility);
        await command.ExecuteNonQueryAsync(Ct);
        return id;
    }

    private async Task<string> EligibilityOfAsync(Guid id)
    {
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT eligibility FROM monitored_repositories WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }
}
