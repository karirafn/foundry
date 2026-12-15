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
/// The AddSuggestionVetting migration gives every stored suggestion one version, its round-0 text, and moves no state.
/// Runs locally against SQLite.
/// </summary>
public sealed class WhenAddSuggestionVettingMigrationRuns : IAsyncLifetime, IAsyncDisposable
{
    private const string PreviousMigrationId = "20261211202305_AddMetricSnapshots";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"suggestion-vetting-migration-{Guid.NewGuid():N}.db");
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
    public async Task AStoredSuggestionGetsExactlyOneRoundZeroVersionOfItsText()
    {
        // Arrange
        Guid suggestionId = await InsertSuggestionAsync("open");

        // Act
        await _dbContext.Database.MigrateAsync(Ct);

        // Assert
        List<VersionRow> versions = await _dbContext.Database
            .SqlQuery<VersionRow>($"""
                SELECT round AS Round, title AS Title, summary AS Summary, change AS Change,
                       acceptance_criteria AS AcceptanceCriteria, vetter_reason AS VetterReason, vetting_run_id AS VettingRunId
                FROM suggestion_versions WHERE suggestion_id = {suggestionId}
                """)
            .ToListAsync(Ct);
        VersionRow version = versions.ShouldHaveSingleItem();
        version.ShouldBe(new VersionRow(0, "Title", "Summary", "Change", "[\"Criterion\"]", null, null));
    }

    [Fact]
    public async Task NoStoredSuggestionChangesState()
    {
        // Arrange
        Guid open = await InsertSuggestionAsync("open");
        Guid dismissed = await InsertSuggestionAsync("dismissed");

        // Act
        await _dbContext.Database.MigrateAsync(Ct);

        // Assert
        List<string> openState = await _dbContext.Database
            .SqlQuery<string>($"SELECT state AS Value FROM suggestions WHERE id = {open}")
            .ToListAsync(Ct);
        List<string> dismissedState = await _dbContext.Database
            .SqlQuery<string>($"SELECT state AS Value FROM suggestions WHERE id = {dismissed}")
            .ToListAsync(Ct);
        openState.ShouldSatisfyAllConditions(
            () => openState.ShouldHaveSingleItem().ShouldBe("open"),
            () => dismissedState.ShouldHaveSingleItem().ShouldBe("dismissed"));
    }

    [Fact]
    public async Task RolledBack_DropsTheVersionsTableAndTheVettingColumns()
    {
        // Arrange
        await _dbContext.Database.MigrateAsync(Ct);

        // Act
        await _dbContext.GetService<IMigrator>().MigrateAsync(PreviousMigrationId, cancellationToken: Ct);

        // Assert
        List<string> columns = await _dbContext.Database
            .SqlQuery<string>($"SELECT name AS Value FROM pragma_table_info('suggestions')")
            .ToListAsync(Ct);
        List<string> tables = await _dbContext.Database
            .SqlQuery<string>($"SELECT name AS Value FROM sqlite_master WHERE type = 'table' AND name = 'suggestion_versions'")
            .ToListAsync(Ct);
        columns.ShouldSatisfyAllConditions(
            () => tables.ShouldBeEmpty(),
            () => columns.ShouldNotContain("current_vetting_id"),
            () => columns.ShouldNotContain("vetting_attempts"),
            () => columns.ShouldNotContain("vetting_failure_reason"));
    }

    private async Task<Guid> InsertSuggestionAsync(string state)
    {
        Guid suggestionId = Guid.NewGuid();

        await _dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO suggestions (id, title, summary, change, acceptance_criteria, type, benefit, effort, confidence, state,
                                     state_changed_at, re_raised, uncited_retrospective_verdicts, created_at)
            VALUES ({suggestionId}, 'Title', 'Summary', 'Change', '["Criterion"]', 'feature', 4, 'S', 'medium', {state},
                    '2026-12-07T12:21:30.0000000+00:00', 0, 0, '2026-12-01T09:00:00.0000000+00:00')
            """,
            Ct);
        return suggestionId;
    }

    private sealed record VersionRow(
        int Round,
        string Title,
        string Summary,
        string Change,
        string AcceptanceCriteria,
        string? VetterReason,
        Guid? VettingRunId);
}
