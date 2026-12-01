using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Persistence;

/// <summary>
/// The RecordTransitionOriginAndDemandEscalation migration adds nullable columns with no backfill: a transition row or
/// an escalated issue written before it reads its new fields as unknown, never as a default. Rows are written with the
/// columns, the migration is rolled back (dropping them) and applied again, so the rows predate the columns.
/// </summary>
public sealed class WhenRecordTransitionOriginAndDemandEscalationMigrationRuns : IAsyncLifetime, IAsyncDisposable
{
    private const string PreviousMigrationId = "20261130171128_AddWorkerRunPublishHeldBy";

    private readonly string _dbPath;
    private readonly MonitoredRepositoryId _repositoryId = MonitoredRepositoryId.New();
    private SqliteConnection _connection = null!;
    private FoundryDbContext _dbContext = null!;

    public WhenRecordTransitionOriginAndDemandEscalationMigrationRuns()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"transition-origin-migration-{Guid.NewGuid():N}.db");
    }

    async ValueTask IAsyncLifetime.InitializeAsync()
    {
        _connection = new SqliteConnection($"Data Source={_dbPath}");
        await _connection.OpenAsync();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection, o => o.MigrationsAssembly("Foundry.WebApi"))
            .Options;

        _dbContext = new FoundryDbContext(options, DataProtectionProvider.Create("migration-test"));

        await _dbContext.Database.MigrateAsync(TestContext.Current.CancellationToken);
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

    private async Task RecreateNewColumnsAsync(params Issue[] issues)
    {
        _dbContext.Set<Issue>().AddRange(issues);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        await _dbContext.Database.MigrateAsync(PreviousMigrationId, TestContext.Current.CancellationToken);
        await _dbContext.Database.MigrateAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ExistingTransitionRows_ReadNoRunAndNoActor()
    {
        // Arrange
        DetectedIssue detected = new IssueBuilder().WithMonitoredRepositoryId(_repositoryId).Detected();

        // Act
        await RecreateNewColumnsAsync(detected);

        // Assert
        IssueStepTransition row = await _dbContext.Set<IssueStepTransition>()
            .SingleAsync(t => t.IssueId == detected.Id, TestContext.Current.CancellationToken);
        row.ShouldSatisfyAllConditions(
            () => row.State.ShouldBe("detected"),
            () => row.WorkerRunId.ShouldBeNull(),
            () => row.Actor.ShouldBeNull());
    }

    [Fact]
    public async Task ExistingEscalatedIssues_ReadNoEscalationTimeOrCause()
    {
        // Arrange
        RevisionQueuedIssue escalated = new IssueBuilder().WithMonitoredRepositoryId(_repositoryId).RevisionQueuedFromReviewFindings();

        // Act
        await RecreateNewColumnsAsync(escalated);

        // Assert
        Issue issue = await _dbContext.Set<Issue>()
            .SingleAsync(i => i.Id == escalated.Id, TestContext.Current.CancellationToken);
        issue.ShouldSatisfyAllConditions(
            () => issue.DemandEscalated.ShouldBeTrue(),
            () => issue.DemandEscalatedAt.ShouldBeNull(),
            () => issue.DemandEscalationCause.ShouldBeNull());
    }
}
