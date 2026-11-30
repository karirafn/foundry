using Foundry.WebApi.Persistence;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Monitoring.Persistence;

/// <summary>
/// Verifies the ReplaceProviderRebaseWithPublisherRebase migration against a database holding an unresolved rebase
/// episode that was waiting for a provider rebase to land.
/// </summary>
public sealed class WhenReplaceProviderRebaseWithPublisherRebaseMigrationRuns : IAsyncLifetime, IAsyncDisposable
{
    private const string PreviousMigrationId = "20261130104700_AddIssueBaseMovedFixBudgetGranted";
    private const string TargetMigrationId = "20261130114254_ReplaceProviderRebaseWithPublisherRebase";
    private const string PreRebaseHead = "1111111111111111111111111111111111111111";

    private readonly string _dbPath;
    private readonly Guid _repositoryId = Guid.NewGuid();
    private SqliteConnection _connection = null!;
    private FoundryDbContext _dbContext = null!;

    public WhenReplaceProviderRebaseWithPublisherRebaseMigrationRuns()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"publisher-rebase-migration-{Guid.NewGuid():N}.db");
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
        await InsertRepositoryAsync();
        await InsertUnresolvedEpisodeAsync();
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
    public async Task Up_ClearsTheRequestOfAnUnresolvedEpisodeAndStartsItsStaleHeadCountAtZero()
    {
        // Act
        await _dbContext.Database.MigrateAsync(TargetMigrationId, TestContext.Current.CancellationToken);

        // Assert
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText =
            "SELECT requested_at, stale_head_attempts, transient_failures FROM pending_rebases WHERE issue_number = 7;";
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        (await reader.ReadAsync(TestContext.Current.CancellationToken)).ShouldBeTrue();
        (await reader.IsDBNullAsync(0, TestContext.Current.CancellationToken)).ShouldBeTrue();
        reader.GetInt64(1).ShouldBe(0);
        reader.GetInt64(2).ShouldBe(1);
    }

    [Fact]
    public async Task Up_DropsThePreRebaseHeadColumn()
    {
        // Act
        await _dbContext.Database.MigrateAsync(TargetMigrationId, TestContext.Current.CancellationToken);

        // Assert
        (await ReadColumnsAsync()).ShouldNotContain("pre_rebase_head_sha");
    }

    [Fact]
    public async Task Down_ReAddsThePreRebaseHeadColumnAsNullableAndDropsTheStaleHeadCount()
    {
        // Arrange
        await _dbContext.Database.MigrateAsync(TargetMigrationId, TestContext.Current.CancellationToken);

        // Act
        await _dbContext.Database.MigrateAsync(PreviousMigrationId, TestContext.Current.CancellationToken);

        // Assert
        List<string> columns = await ReadColumnsAsync();
        columns.ShouldContain("pre_rebase_head_sha");
        columns.ShouldNotContain("stale_head_attempts");
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT pre_rebase_head_sha FROM pending_rebases WHERE issue_number = 7;";
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        (await reader.ReadAsync(TestContext.Current.CancellationToken)).ShouldBeTrue();
        (await reader.IsDBNullAsync(0, TestContext.Current.CancellationToken)).ShouldBeTrue();
    }

    private async Task<List<string>> ReadColumnsAsync()
    {
        List<string> columns = [];
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT name FROM pragma_table_info('pending_rebases');";
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            columns.Add(reader.GetString(0));
        }

        return columns;
    }

    private async Task InsertRepositoryAsync()
    {
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText =
            "INSERT INTO monitored_repositories (id, slug, host, is_active, position, apply_branch_rules, webhook_hook_id) " +
            "VALUES ($id, 'owner/repo', 'github.com', 1, 0, 0, $hookId);";
        command.Parameters.AddWithValue("$id", _repositoryId.ToString());
        command.Parameters.AddWithValue("$hookId", Guid.NewGuid().ToString("N"));
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task InsertUnresolvedEpisodeAsync()
    {
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText =
            "INSERT INTO pending_rebases " +
            "(monitored_repository_id, issue_number, entered_rebase_pending_at, pre_rebase_head_sha, requested_at, " +
            " transient_failures, next_attempt_at, resolved_at) " +
            "VALUES ($repoId, 7, '2026-11-30 10:00:00+00:00', $head, '2026-11-30 10:00:05+00:00', 1, " +
            " '2026-11-30 10:00:15+00:00', NULL);";
        command.Parameters.AddWithValue("$repoId", _repositoryId.ToString());
        command.Parameters.AddWithValue("$head", PreRebaseHead);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
