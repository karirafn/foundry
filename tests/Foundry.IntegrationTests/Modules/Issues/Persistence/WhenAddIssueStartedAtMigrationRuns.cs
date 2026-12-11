using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Persistence;

/// <summary>
/// The AddIssueStartedAt migration backfills each issue's start from its first claim row in the step transition log,
/// falling back to its detection time for an issue that must have been claimed before the log began. Issues are
/// written with the column, the migration is rolled back (dropping it) and applied again, so the rows predate the
/// column. Runs locally against SQLite.
/// </summary>
public sealed class WhenAddIssueStartedAtMigrationRuns : IAsyncLifetime, IAsyncDisposable
{
    private const string PreviousMigrationId = "20261210180103_AddPackageSourceUnreachableSince";

    private static readonly DateTimeOffset DetectedAt = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LogStart = new(2026, 11, 24, 9, 0, 0, TimeSpan.Zero);

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"started-at-migration-{Guid.NewGuid():N}.db");
    private readonly MonitoredRepositoryId _repositoryId = MonitoredRepositoryId.New();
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

        await _dbContext.Database.MigrateAsync(Ct);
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

    private IssueBuilder Builder(int number) => new IssueBuilder()
        .WithMonitoredRepositoryId(_repositoryId)
        .WithIssueNumber(number)
        .WithDetectedAt(DetectedAt)
        .WithTransitionedAt(LogStart);

    [Fact]
    public async Task AnIssueWithClaimRows_StartsAtItsEarliestClaimOfAnyKind()
    {
        // Arrange
        await SeedAsync(Builder(1).ReviewQueued());
        await AddTransitionAsync(1, "review_in_progress", LogStart.AddHours(3));
        await AddTransitionAsync(1, "in_progress", LogStart.AddHours(1));
        await AddTransitionAsync(1, "revision_in_progress", LogStart.AddHours(2));
        await AddTransitionAsync(1, "queued", LogStart);

        // Act
        await _dbContext.Database.MigrateAsync(Ct);

        // Assert
        (await StartedAtAsync(1)).ShouldBe(LogStart.AddHours(1));
    }

    [Fact]
    public async Task ALiveIssueWithNoClaimRow_StartsAtItsDetection()
    {
        // Arrange
        await SeedAsync(Builder(1).ReviewQueued());

        // Act
        await _dbContext.Database.MigrateAsync(Ct);

        // Assert
        (await StartedAtAsync(1)).ShouldBe(DetectedAt);
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("detected")]
    [InlineData("triage_queued")]
    [InlineData("triage_blocked")]
    public async Task AnUnclaimedOrCompletedIssueWithNoClaimRow_IsNotStarted(string state)
    {
        // Arrange
        Issue issue = state switch
        {
            "completed" => Builder(1).WithCompletedAt(LogStart).Merged(),
            "detected" => Builder(1).Detected(),
            "triage_queued" => Builder(1).TriageQueued(),
            _ => Builder(1).TriageBlocked([2]),
        };
        await SeedAsync(issue);

        // Act
        await _dbContext.Database.MigrateAsync(Ct);

        // Assert
        (await StartedAtAsync(1)).ShouldBeNull();
    }

    [Fact]
    public async Task ACompletedIssueWithAClaimRow_StartsAtThatClaim()
    {
        // Arrange
        await SeedAsync(Builder(1).WithCompletedAt(LogStart.AddDays(1)).Merged());
        await AddTransitionAsync(1, "triage_in_progress", LogStart.AddMinutes(5));

        // Act
        await _dbContext.Database.MigrateAsync(Ct);

        // Assert
        (await StartedAtAsync(1)).ShouldBe(LogStart.AddMinutes(5));
    }

    [Fact]
    public async Task RolledBack_DropsTheColumn()
    {
        // Act
        await _dbContext.GetService<IMigrator>().MigrateAsync(PreviousMigrationId, cancellationToken: Ct);

        // Assert
        List<string> columns = await _dbContext.Database
            .SqlQuery<string>($"SELECT name AS Value FROM pragma_table_info('issues')")
            .ToListAsync(Ct);
        columns.ShouldSatisfyAllConditions(
            () => columns.ShouldNotContain("started_at"),
            () => columns.ShouldContain("detected_at"));
    }

    private async Task SeedAsync(Issue issue)
    {
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(Ct);
        _dbContext.ChangeTracker.Clear();
        await _dbContext.Database.ExecuteSqlAsync($"DELETE FROM issue_step_transitions", Ct);
        await _dbContext.GetService<IMigrator>().MigrateAsync(PreviousMigrationId, cancellationToken: Ct);
    }

    private async Task AddTransitionAsync(int issueNumber, string state, DateTimeOffset enteredAt)
    {
        string enteredAtText = enteredAt.UtcDateTime.ToString("O");
        await _dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO issue_step_transitions (issue_id, state, lifecycle_step, round, entered_at)
            SELECT id, {state}, 'implement', 1, {enteredAtText} FROM issues WHERE issue_number = {issueNumber}
            """,
            Ct);
    }

    private async Task<DateTimeOffset?> StartedAtAsync(int issueNumber)
    {
        Issue issue = await _dbContext.Set<Issue>()
            .AsNoTracking()
            .SingleAsync(i => i.MonitoredRepositoryId == _repositoryId && i.IssueNumber == issueNumber, Ct);
        return issue.StartedAt;
    }
}
