using Foundry.WebApi.Persistence;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Improvement.Persistence.PostmortemBackfillTests;

/// <summary>
/// Verifies the real AddPostmortems migration against rows seeded through raw ADO.NET before it runs: a diagnosed issue
/// gets a completed record, every other completed issue a record skipped as untracked, and Down removes the table.
/// </summary>
public sealed class WhenMigrationRunsOnExistingIssues : IAsyncLifetime, IAsyncDisposable
{
    private const string PreviousMigrationId = "20261203141436_AddWorkerRunLanguageLoads";
    private const string TargetMigrationId = "20261204090742_AddPostmortems";
    private const string EnteredStateAt = "2026-11-20T10:15:00.0000000Z";

    private readonly string _dbPath;
    private SqliteConnection _connection = null!;
    private FoundryDbContext _dbContext = null!;

    public WhenMigrationRunsOnExistingIssues()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"migration-test-{Guid.NewGuid():N}.db");
    }

    async ValueTask IAsyncLifetime.InitializeAsync()
    {
        _connection = new SqliteConnection($"Data Source={_dbPath}");
        await _connection.OpenAsync();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection, o => o.MigrationsAssembly("Foundry.WebApi"))
            .Options;

        _dbContext = new FoundryDbContext(
            options,
            DataProtectionProvider.Create("migration-test"));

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
    public async Task ACompletedIssueWithADiagnosis_GetsOneCompletedRecordAtTheTimeItEnteredItsState()
    {
        // Arrange
        Guid id = await InsertIssueAsync("completed");
        await InsertDiagnosisAsync(id);
        await InsertDiagnosisAsync(id);

        // Act
        await _dbContext.Database.MigrateAsync(TargetMigrationId, TestContext.Current.CancellationToken);

        // Assert
        (await LoadRecordsAsync(id)).ShouldHaveSingleItem().ShouldBe(new BackfilledRecord("completed", "", EnteredStateAt, NamesNoEntryOrRun: true));
    }

    [Fact]
    public async Task AFailedIssueWithADiagnosis_GetsACompletedRecord()
    {
        // Arrange
        Guid id = await InsertIssueAsync("failed");
        await InsertDiagnosisAsync(id);

        // Act
        await _dbContext.Database.MigrateAsync(TargetMigrationId, TestContext.Current.CancellationToken);

        // Assert
        (await LoadRecordsAsync(id)).ShouldHaveSingleItem().Status.ShouldBe("completed");
    }

    [Fact]
    public async Task ACompletedIssueWithNoDiagnosis_GetsARecordSkippedAsUntracked()
    {
        // Arrange
        Guid id = await InsertIssueAsync("completed");

        // Act
        await _dbContext.Database.MigrateAsync(TargetMigrationId, TestContext.Current.CancellationToken);

        // Assert
        (await LoadRecordsAsync(id)).ShouldHaveSingleItem().ShouldBe(new BackfilledRecord("skipped", "untracked", EnteredStateAt, NamesNoEntryOrRun: true));
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("queued")]
    public async Task AnIssueThatIsNotCompletedAndHasNoDiagnosis_GetsNoRecord(string state)
    {
        // Arrange
        Guid id = await InsertIssueAsync(state);

        // Act
        await _dbContext.Database.MigrateAsync(TargetMigrationId, TestContext.Current.CancellationToken);

        // Assert
        (await LoadRecordsAsync(id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task BackfilledRecords_ReadBackThroughTheModelWithDistinctIds()
    {
        // Arrange
        await InsertIssueAsync("completed");
        await InsertIssueAsync("completed");

        // Act
        await _dbContext.Database.MigrateAsync(TargetMigrationId, TestContext.Current.CancellationToken);

        // Assert
        List<Guid> ids = await _dbContext.Set<Foundry.Modules.Improvement.Domain.Postmortems.Postmortem>()
            .AsNoTracking()
            .Select(p => p.Id.Value)
            .ToListAsync(TestContext.Current.CancellationToken);
        ids.Count.ShouldBe(2);
        ids.Distinct().Count().ShouldBe(2);
    }

    [Fact]
    public async Task WhenRolledBack_DropsTheTable()
    {
        // Arrange
        await InsertIssueAsync("completed");
        await _dbContext.Database.MigrateAsync(TargetMigrationId, TestContext.Current.CancellationToken);

        // Act
        await _dbContext.Database.MigrateAsync(PreviousMigrationId, TestContext.Current.CancellationToken);

        // Assert
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'postmortems';";
        ((long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!).ShouldBe(0);
    }

    private async Task<Guid> InsertIssueAsync(string state)
    {
        Guid id = Guid.NewGuid();
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText =
            "INSERT INTO issues (id, monitored_repository_id, issue_number, title, author, url, labels, detected_at, " +
            "entered_state_at, state, completed_at, worker_run_id, failure_reason, failed_at, blocked_by, clarifications) " +
            "VALUES ($id, $repositoryId, 7, 'An issue', 'octocat', 'https://github.com/owner/repo/issues/7', " +
            "'[\"foundry\"]', '2026-11-01T08:00:00.0000000Z', $enteredStateAt, $state, $completedAt, $failedRunId, $failureReason, $failedAt, '[]', '[]');";
        command.Parameters.AddWithValue("$id", ToStored(id));
        command.Parameters.AddWithValue("$repositoryId", ToStored(Guid.NewGuid()));
        command.Parameters.AddWithValue("$enteredStateAt", EnteredStateAt);
        command.Parameters.AddWithValue("$state", state);
        command.Parameters.AddWithValue("$completedAt", state == "completed" ? "2026-11-20 10:15:00+00:00" : DBNull.Value);
        bool failed = state == "failed";
        command.Parameters.AddWithValue("$failedRunId", failed ? ToStored(Guid.NewGuid()) : DBNull.Value);
        command.Parameters.AddWithValue("$failureReason", failed ? "The run timed out." : DBNull.Value);
        command.Parameters.AddWithValue("$failedAt", failed ? EnteredStateAt : DBNull.Value);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return id;
    }

    private async Task InsertDiagnosisAsync(Guid issueId)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText =
            "INSERT INTO diagnoses (id, issue_id, worker_run_id, category, summary, evidence, friction, diagnosed_at) " +
            "VALUES ($id, $issueId, $runId, 'missing_tool', 'A summary.', '[]', '[]', '2026-11-20T10:20:00.0000000Z');";
        command.Parameters.AddWithValue("$id", ToStored(Guid.NewGuid()));
        command.Parameters.AddWithValue("$issueId", ToStored(issueId));
        command.Parameters.AddWithValue("$runId", ToStored(Guid.NewGuid()));
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task<List<BackfilledRecord>> LoadRecordsAsync(Guid issueId)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText =
            "SELECT status, coalesce(skipped_reason, ''), finished_at, transition_id IS NULL AND worker_run_id IS NULL " +
            "FROM postmortems WHERE issue_id = $issueId;";
        command.Parameters.AddWithValue("$issueId", ToStored(issueId));
        List<BackfilledRecord> records = [];
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);

        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            records.Add(new BackfilledRecord(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3)));
        }

        return records;
    }

    // EF Core stores a Guid as uppercase text.
    private static string ToStored(Guid id) => id.ToString().ToUpperInvariant();

    /// <summary><paramref name="SkippedReason"/> is empty when the record has none.</summary>
    private sealed record BackfilledRecord(string Status, string SkippedReason, string FinishedAt, bool NamesNoEntryOrRun);
}
