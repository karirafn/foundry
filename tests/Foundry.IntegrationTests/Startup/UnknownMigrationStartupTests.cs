using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Startup;

/// <summary>
/// Verifies that startup refuses a database whose migration history lists migrations this build does not contain,
/// before it applies any migration of its own.
/// </summary>
public sealed class UnknownMigrationStartupTests
{
    private const string UnknownMigrationId = "99991231000000_FromANewerBuild";
    private const string LaterUnknownMigrationId = "99991231000001_AlsoFromANewerBuild";

    [Fact]
    public async Task WhenTheDatabaseHasAnUnknownAppliedMigration_StartupThrowsNamingItAndTheWaysOut()
    {
        // Arrange
        await using FoundryWebAppFactory factory = new();
        await InsertHistoryRowAsync(factory.Connection, LaterUnknownMigrationId);
        await InsertHistoryRowAsync(factory.Connection, UnknownMigrationId);

        // Act
        InvalidOperationException thrown = Should.Throw<InvalidOperationException>(() => factory.Services);

        // Assert
        thrown.Message.ShouldBe(
            "The database was migrated by a newer build of Foundry: it has applied migrations this build does not contain: "
            + $"{UnknownMigrationId}, {LaterUnknownMigrationId}. Foundry has not changed the database. "
            + "Start the build that applied them or a later one, or restore a copy of the database taken before the upgrade.");
    }

    [Fact]
    public async Task WhenTheDatabaseHasAnUnknownAndPendingMigrations_StartupThrowsAndAppliesNothing()
    {
        // Arrange
        await using FoundryWebAppFactory factory = FoundryWebAppFactory.WithEmptyDatabase();
        using (SqliteCommand create = factory.Connection.CreateCommand())
        {
            create.CommandText =
                "CREATE TABLE \"__EFMigrationsHistory\" (\"MigrationId\" TEXT NOT NULL PRIMARY KEY, \"ProductVersion\" TEXT NOT NULL);";
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await InsertHistoryRowAsync(factory.Connection, UnknownMigrationId);

        // Act
        InvalidOperationException thrown = Should.Throw<InvalidOperationException>(() => factory.Services);

        // Assert
        thrown.Message.ShouldContain(UnknownMigrationId);
        (await ReadAppliedMigrationIdsAsync(factory.Connection)).ShouldBe([UnknownMigrationId]);
        (await ReadTableNamesAsync(factory.Connection)).ShouldBe(["__EFMigrationsHistory"]);
    }

    [Fact]
    public async Task WhenTheDatabaseIsFullyMigrated_TheHostStartsWithNoPendingMigrations()
    {
        // Arrange
        await using FoundryWebAppFactory factory = new();
        using IServiceScope scope = factory.Services.CreateScope();
        FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();

        // Act
        IEnumerable<string> pendingMigrations = await dbContext.Database
            .GetPendingMigrationsAsync(TestContext.Current.CancellationToken);

        // Assert
        pendingMigrations.ShouldBeEmpty();
    }

    private static async Task InsertHistoryRowAsync(SqliteConnection connection, string migrationId)
    {
        await using SqliteCommand insert = connection.CreateCommand();
        insert.CommandText = "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ($id, '99.0.0');";
        insert.Parameters.AddWithValue("$id", migrationId);
        await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<List<string>> ReadAppliedMigrationIdsAsync(SqliteConnection connection)
    {
        await using SqliteCommand query = connection.CreateCommand();
        query.CommandText = "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\";";
        return await ReadFirstColumnAsync(query);
    }

    private static async Task<List<string>> ReadTableNamesAsync(SqliteConnection connection)
    {
        await using SqliteCommand query = connection.CreateCommand();
        query.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
        return await ReadFirstColumnAsync(query);
    }

    private static async Task<List<string>> ReadFirstColumnAsync(SqliteCommand query)
    {
        await using SqliteDataReader reader = await query.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        List<string> values = [];
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }
}
