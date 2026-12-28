using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Foundry.WebApi.Persistence;

/// <summary>
/// Writes a pre-migration Database Backup before startup migrates an existing database, and stops startup when it
/// fails: the upgrade is the moment the backup exists for (ADR 0149).
/// </summary>
internal static partial class PreMigrationBackup
{
    public static async Task RunAsync(
        DatabaseFacade database,
        BackupOptions options,
        DatabaseBackupWriter writer,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        string? databaseFile = DatabaseBackupWriter.ResolveDatabaseFile(database);
        if (databaseFile is null)
        {
            return;
        }

        // A new database has nothing to lose, and a migrated one is not about to change.
        IEnumerable<string> applied = await database.GetAppliedMigrationsAsync(cancellationToken);
        IEnumerable<string> pending = await database.GetPendingMigrationsAsync(cancellationToken);
        if (!applied.Any() || !pending.Any())
        {
            return;
        }

        if (options.SkipBeforeMigration)
        {
            LogSkipped(logger, BackupOptions.SkipBeforeMigrationKey);
            return;
        }

        try
        {
            await writer.WriteAsync(databaseFile, BackupKind.PreMigration, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException(
                $"Foundry did not migrate the database, because the backup before migrating failed. {ex.Message} "
                + $"Fix the cause and start Foundry again, or set {BackupOptions.SkipBeforeMigrationKey} to true to migrate without a backup.",
                ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Key} is true, so the database is migrated without a backup.")]
    private static partial void LogSkipped(ILogger logger, string key);
}
