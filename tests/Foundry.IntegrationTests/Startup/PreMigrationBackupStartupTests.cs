using Foundry.IntegrationTests.Smoke;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Startup;

/// <summary>
/// Verifies that startup writes a pre-migration backup before it migrates an existing database, and stops before
/// migrating when that backup fails.
/// </summary>
public sealed class PreMigrationBackupStartupTests : IDisposable
{
    private readonly DirectoryInfo _backups = Directory.CreateTempSubdirectory("foundry-backups-");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _backups.Delete(recursive: true);

    [Fact]
    public async Task WhenAnAppliedAndAPendingMigrationExist_APreMigrationBackupOfTheUnmigratedDatabaseIsWrittenFirst()
    {
        // Arrange
        await using FoundryWebAppFactory factory = FoundryWebAppFactory.WithEmptyFileDatabase(Settings(_backups.FullName));
        string lastMigration = await MigrateAllButTheLastAsync(factory.Connection);

        // Act
        _ = factory.Services;

        // Assert
        string backup = Directory.GetDirectories(_backups.FullName).ShouldHaveSingleItem();
        Path.GetFileName(backup).ShouldMatch(@"^\d{8}T\d{6}Z-pre-migration$");
        (await ReadAppliedMigrationsAsync(Path.Combine(backup, "foundry.db"))).ShouldNotContain(lastMigration);
        (await ReadAppliedMigrationsAsync(factory.Connection)).ShouldContain(lastMigration);
    }

    [Fact]
    public async Task WhenNoDirectoryIsConfigured_ThePreMigrationBackupGoesBesideTheDatabase()
    {
        // Arrange
        await using FoundryWebAppFactory factory = FoundryWebAppFactory.WithEmptyFileDatabase();
        await MigrateAllButTheLastAsync(factory.Connection);

        // Act
        _ = factory.Services;

        // Assert
        string besideDatabase = Path.Combine(Path.GetDirectoryName(factory.Connection.DataSource)!, "backups");
        Path.GetFileName(Directory.GetDirectories(besideDatabase).ShouldHaveSingleItem()).ShouldEndWith("-pre-migration");
    }

    [Fact]
    public async Task WhenThePreMigrationBackupFails_StartupStopsBeforeMigratingAndNamesTheWayPast()
    {
        // Arrange
        string missing = Path.Combine(_backups.FullName, "not-mounted");
        await using FoundryWebAppFactory factory = FoundryWebAppFactory.WithEmptyFileDatabase(Settings(missing));
        string lastMigration = await MigrateAllButTheLastAsync(factory.Connection);

        // Act
        InvalidOperationException thrown = Should.Throw<InvalidOperationException>(() => factory.Services);

        // Assert
        thrown.Message.ShouldContain($"'{missing}'");
        thrown.Message.ShouldContain("The configured directory does not exist.");
        thrown.Message.ShouldContain("Backup:SkipBeforeMigration");
        (await ReadAppliedMigrationsAsync(factory.Connection)).ShouldNotContain(lastMigration);
        Directory.Exists(missing).ShouldBeFalse();
    }

    [Fact]
    public async Task WhenSkipBeforeMigrationIsTrue_ItMigratesWithoutABackupAndWarnsNamingTheKey()
    {
        // Arrange
        string missing = Path.Combine(_backups.FullName, "not-mounted");
        using CapturedLogs logs = new();
        await using FoundryWebAppFactory factory = FoundryWebAppFactory.WithEmptyFileDatabase(
            new Dictionary<string, string> { ["Backup:Directory"] = missing, ["Backup:SkipBeforeMigration"] = "true" },
            services => services.AddSingleton<ILoggerProvider>(logs));
        string lastMigration = await MigrateAllButTheLastAsync(factory.Connection);

        // Act
        _ = factory.Services;

        // Assert
        (await ReadAppliedMigrationsAsync(factory.Connection)).ShouldContain(lastMigration);
        logs.Entries.ShouldContain(entry => entry.Level == LogLevel.Warning
            && entry.Message == "Backup:SkipBeforeMigration is true, so the database is migrated without a backup.");
    }

    [Fact]
    public async Task WhenNoMigrationIsPending_NoBackupIsWritten()
    {
        // Arrange
        await using FoundryWebAppFactory factory = FoundryWebAppFactory.WithEmptyFileDatabase(Settings(_backups.FullName));
        await using (FoundryDbContext dbContext = CreateDbContext(factory.Connection))
        {
            await dbContext.Database.MigrateAsync(Ct);
        }

        // Act
        _ = factory.Services;

        // Assert
        Directory.GetFileSystemEntries(_backups.FullName).ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheDatabaseIsNew_ItIsMigratedWithoutABackup()
    {
        // Arrange
        await using FoundryWebAppFactory factory = FoundryWebAppFactory.WithEmptyFileDatabase(Settings(_backups.FullName));

        // Act
        _ = factory.Services;

        // Assert
        Directory.GetFileSystemEntries(_backups.FullName).ShouldBeEmpty();
        (await ReadAppliedMigrationsAsync(factory.Connection)).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task WhenTheBackupDirectoryIsNotFullyQualified_StartupFailsNamingTheKeyAndTheValue()
    {
        // Arrange
        await using FoundryWebAppFactory factory = FoundryWebAppFactory.WithEmptyFileDatabase(Settings("relative/backups"));

        // Act
        InvalidOperationException thrown = Should.Throw<InvalidOperationException>(() => factory.Services);

        // Assert
        thrown.Message.ShouldBe("Backup:Directory must be a fully qualified path, but is 'relative/backups'.");
    }

    private static Dictionary<string, string> Settings(string backupDirectory) => new() { ["Backup:Directory"] = backupDirectory };

    private static async Task<string> MigrateAllButTheLastAsync(SqliteConnection connection)
    {
        await using FoundryDbContext dbContext = CreateDbContext(connection);
        string[] migrations = [.. dbContext.Database.GetMigrations()];
        await dbContext.GetService<IMigrator>().MigrateAsync(migrations[^2], cancellationToken: Ct);
        return migrations[^1];
    }

    private static FoundryDbContext CreateDbContext(SqliteConnection connection) =>
        new(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(connection).Options);

    private static async Task<List<string>> ReadAppliedMigrationsAsync(string databaseFile)
    {
        await using SqliteConnection connection = new($"Data Source={databaseFile};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(Ct);
        return await ReadAppliedMigrationsAsync(connection);
    }

    private static async Task<List<string>> ReadAppliedMigrationsAsync(SqliteConnection connection)
    {
        await using SqliteCommand query = connection.CreateCommand();
        query.CommandText = "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\";";
        await using SqliteDataReader reader = await query.ExecuteReaderAsync(Ct);
        List<string> ids = [];
        while (await reader.ReadAsync(Ct))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }
}
