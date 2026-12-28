using System.Globalization;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Options;

namespace Foundry.WebApi.Persistence;

internal enum BackupKind
{
    Daily,
    PreMigration,
}

/// <summary>
/// Writes one Database Backup: a <c>VACUUM INTO</c> snapshot of the database and a copy of the Data Protection key ring,
/// built under a <c>.partial</c> name and renamed only once it is complete and checked (ADR 0149).
/// </summary>
internal sealed partial class DatabaseBackupWriter(
    BackupOptions options,
    IOptions<KeyManagementOptions> keyManagement,
    TimeProvider timeProvider,
    Func<string, long?> availableFreeSpace,
    ILogger<DatabaseBackupWriter> logger)
{
    internal const int DailyBackupsKept = 7;
    internal const int PreMigrationBackupsKept = 3;
    internal const long FreeSpaceMargin = 1L << 30;
    internal const string DatabaseFileName = "foundry.db";
    internal const string KeyRingDirectoryName = "dp-keys";
    internal const string DefaultDirectoryName = "backups";
    private const string PartialSuffix = ".partial";
    private const string TimestampFormat = "yyyyMMdd'T'HHmmss'Z'";

    private const UnixFileMode OwnerOnlyDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>
    /// The database file behind <paramref name="database"/>'s own connection, which tests replace, or
    /// <see langword="null"/> when it is not a file.
    /// </summary>
    public static string? ResolveDatabaseFile(DatabaseFacade database) =>
        SqliteDataDirectory.ResolveDatabaseFile(database.GetDbConnection().ConnectionString);

    public string ResolveBackupDirectory(string databaseFile) =>
        options.Directory ?? Path.Combine(Path.GetDirectoryName(databaseFile)!, DefaultDirectoryName);

    public bool HasDailyBackupOn(string databaseFile, DateOnly date)
    {
        string backupDirectory = ResolveBackupDirectory(databaseFile);
        if (!Directory.Exists(backupDirectory))
        {
            return false;
        }

        string datePart = date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        return ListBackups(backupDirectory).Any(backup => backup.Kind == BackupKind.Daily && backup.Name.StartsWith(datePart, StringComparison.Ordinal));
    }

    /// <summary>Writes a backup of <paramref name="databaseFile"/> and returns its directory.</summary>
    /// <exception cref="InvalidOperationException">The backup failed; the message names the backup directory and the cause.</exception>
    public async Task<string> WriteAsync(string databaseFile, BackupKind kind, CancellationToken cancellationToken)
    {
        string backupDirectory = ResolveBackupDirectory(databaseFile);

        try
        {
            string written = await WriteIntoAsync(backupDirectory, databaseFile, kind, cancellationToken);
            DeleteExpiredBackups(backupDirectory, BackupKind.Daily, DailyBackupsKept);
            DeleteExpiredBackups(backupDirectory, BackupKind.PreMigration, PreMigrationBackupsKept);
            return written;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException($"The {KindName(kind)} backup to '{backupDirectory}' failed: {ex.Message}", ex);
        }
    }

    internal static long? ReadAvailableFreeSpace(string directory)
    {
        try
        {
            return new DriveInfo(directory).AvailableFreeSpace;
        }
        catch (ArgumentException)
        {
            // DriveInfo accepts a drive letter or a fully qualified local path; a UNC share has neither, so the check
            // is skipped and a full volume fails the copy instead.
            return null;
        }
    }

    private async Task<string> WriteIntoAsync(string backupDirectory, string databaseFile, BackupKind kind, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(backupDirectory))
        {
            if (options.Directory is not null)
            {
                throw new DirectoryNotFoundException(
                    "The configured directory does not exist. Foundry does not create it, so that an unmounted drive is noticed.");
            }

            CreateOwnerOnlyDirectory(backupDirectory);
        }

        DeleteInterruptedBackups(backupDirectory);
        EnsureFreeSpace(backupDirectory, databaseFile);

        string name = timeProvider.GetUtcNow().UtcDateTime.ToString(TimestampFormat, CultureInfo.InvariantCulture) + "-" + KindName(kind);
        string finalPath = Path.Combine(backupDirectory, name);
        string partialPath = finalPath + PartialSuffix;

        if (Directory.Exists(finalPath))
        {
            throw new IOException($"A backup named '{name}' already exists.");
        }

        CreateOwnerOnlyDirectory(partialPath);
        try
        {
            string copy = Path.Combine(partialPath, DatabaseFileName);
            await SnapshotAsync(databaseFile, copy, cancellationToken);
            await VerifyAsync(copy, cancellationToken);

            // After the database, so every key that encrypted a value in the copy is already in the key ring.
            CopyKeyRing(partialPath, finalPath);

            Directory.Move(partialPath, finalPath);
        }
        catch
        {
            DeletePartial(partialPath);
            throw;
        }

        LogBackupWritten(KindName(kind), finalPath);
        return finalPath;
    }

    private void EnsureFreeSpace(string backupDirectory, string databaseFile)
    {
        long? available = availableFreeSpace(backupDirectory);
        if (available is null)
        {
            return;
        }

        FileInfo wal = new(databaseFile + "-wal");
        long needed = new FileInfo(databaseFile).Length + (wal.Exists ? wal.Length : 0) + FreeSpaceMargin;
        if (available < needed)
        {
            throw new IOException($"Backup needs {needed} bytes free in {backupDirectory} but only {available} are available.");
        }
    }

    private static async Task SnapshotAsync(string databaseFile, string copy, CancellationToken cancellationToken)
    {
        // VACUUM INTO accepts an empty target, so the file is created first with owner-only access instead of having
        // its mode changed after SQLite has written data into it.
        await CreateOwnerOnlyFile(copy).DisposeAsync();

        string source = new SqliteConnectionStringBuilder
        {
            DataSource = databaseFile,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();

        await using SqliteConnection connection = new(source);
        await connection.OpenAsync(cancellationToken);
        await using SqliteCommand vacuum = connection.CreateCommand();
        vacuum.CommandText = "VACUUM INTO $target;";
        vacuum.Parameters.AddWithValue("$target", copy);
        await vacuum.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Switches the copy to WAL, which <c>VACUUM INTO</c> does not carry over and Foundry's concurrent readers and writer
    /// need, and runs <c>PRAGMA quick_check</c> on it.
    /// </summary>
    internal static async Task VerifyAsync(string copy, CancellationToken cancellationToken)
    {
        string target = new SqliteConnectionStringBuilder
        {
            DataSource = copy,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString();

        await using SqliteConnection connection = new(target);
        await connection.OpenAsync(cancellationToken);

        await using SqliteCommand walCommand = connection.CreateCommand();
        walCommand.CommandText = "PRAGMA journal_mode=WAL;";
        string? journalMode = Convert.ToString(await walCommand.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        if (!string.Equals(journalMode, "wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"The copy could not be switched to WAL: journal_mode is '{journalMode}'.");
        }

        await using SqliteCommand checkCommand = connection.CreateCommand();
        checkCommand.CommandText = "PRAGMA quick_check;";
        string? quickCheck = Convert.ToString(await checkCommand.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        if (quickCheck != "ok")
        {
            throw new InvalidOperationException($"PRAGMA quick_check on the copy returned '{quickCheck}' instead of 'ok'.");
        }
    }

    private void CopyKeyRing(string partialPath, string finalPath)
    {
        if (keyManagement.Value.XmlRepository is not FileSystemXmlRepository repository)
        {
            LogKeyRingNotFileBased(finalPath);
            return;
        }

        string target = Path.Combine(partialPath, KeyRingDirectoryName);
        CreateOwnerOnlyDirectory(target);

        if (!repository.Directory.Exists)
        {
            return;
        }

        foreach (FileInfo key in repository.Directory.EnumerateFiles("*.xml", SearchOption.TopDirectoryOnly))
        {
            using FileStream source = key.OpenRead();
            using FileStream destination = CreateOwnerOnlyFile(Path.Combine(target, key.Name));
            source.CopyTo(destination);
        }
    }

    private void DeleteInterruptedBackups(string backupDirectory)
    {
        foreach (DirectoryInfo partial in new DirectoryInfo(backupDirectory).EnumerateDirectories())
        {
            if (PartialName().IsMatch(partial.Name))
            {
                DeletePartial(partial.FullName);
            }
        }
    }

    private void DeletePartial(string partialPath)
    {
        try
        {
            if (Directory.Exists(partialPath))
            {
                Directory.Delete(partialPath, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogDeleteFailed(ex, partialPath);
        }
    }

    private void DeleteExpiredBackups(string backupDirectory, BackupKind kind, int kept)
    {
        IEnumerable<string> expired = ListBackups(backupDirectory)
            .Where(backup => backup.Kind == kind)
            .Select(backup => backup.Name)
            .OrderDescending(StringComparer.Ordinal)
            .Skip(kept);

        foreach (string name in expired)
        {
            string path = Path.Combine(backupDirectory, name);
            try
            {
                Directory.Delete(path, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogDeleteFailed(ex, path);
            }
        }
    }

    private static IEnumerable<(string Name, BackupKind Kind)> ListBackups(string backupDirectory) =>
        new DirectoryInfo(backupDirectory)
            .EnumerateDirectories()
            .Select(directory => (directory.Name, Match: BackupName().Match(directory.Name)))
            .Where(entry => entry.Match.Success)
            .Select(entry => (entry.Name, entry.Match.Groups["kind"].Value == "daily" ? BackupKind.Daily : BackupKind.PreMigration));

    private static string KindName(BackupKind kind) => kind == BackupKind.Daily ? "daily" : "pre-migration";

    private static void CreateOwnerOnlyDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, OwnerOnlyDirectory);
        }
    }

    private static FileStream CreateOwnerOnlyFile(string path)
    {
        FileStreamOptions fileOptions = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            fileOptions.UnixCreateMode = OwnerOnlyFile;
        }

        return new FileStream(path, fileOptions);
    }

    [GeneratedRegex(@"^\d{8}T\d{6}Z-(?<kind>daily|pre-migration)$", RegexOptions.CultureInvariant)]
    private static partial Regex BackupName();

    [GeneratedRegex(@"^\d{8}T\d{6}Z-(daily|pre-migration)\.partial$", RegexOptions.CultureInvariant)]
    private static partial Regex PartialName();

    [LoggerMessage(Level = LogLevel.Information, Message = "Wrote the {Kind} database backup {Path}.")]
    private partial void LogBackupWritten(string kind, string path);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "The Data Protection key ring is not file-based, so the backup {Path} holds the database only and its stored secrets cannot be decrypted after a restore.")]
    private partial void LogKeyRingNotFileBased(string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not delete the backup directory {Path}.")]
    private partial void LogDeleteFailed(Exception exception, string path);
}
