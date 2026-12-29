using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Foundry.UnitTests.Shared.Persistence.DatabaseBackupWriterTests;

/// <summary>A live WAL database, a key ring and a backup writer, all under one temp directory.</summary>
internal sealed class BackupScene : IDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 30, 15, TimeSpan.Zero);

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("foundry-backup-");

    // Held open as the host holds its connections, so the database keeps its -wal file.
    private readonly SqliteConnection _live;

    public BackupScene()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(KeyRingDirectory);

        _live = OpenDatabase();
        Execute(_live, "PRAGMA journal_mode=WAL; CREATE TABLE items (id INTEGER PRIMARY KEY, grp INTEGER NOT NULL, value TEXT NOT NULL);");
        Execute(_live, "INSERT INTO items (grp, value) VALUES (0, 'seed'), (0, 'seed');");
    }

    public string DataDirectory => Path.Combine(_root.FullName, "data");

    public string DatabaseFile => Path.Combine(DataDirectory, "foundry.db");

    public string KeyRingDirectory => Path.Combine(_root.FullName, "dp-keys");

    public string ConfiguredBackupDirectory => Path.Combine(_root.FullName, "configured-backups");

    public string ConfiguredBackupDirectoryCreated() => Directory.CreateDirectory(ConfiguredBackupDirectory).FullName;

    public string DefaultBackupDirectory => Path.Combine(DataDirectory, "backups");

    public CapturingLogger<DatabaseBackupWriter> Logger { get; } = new();

    public IXmlRepository? KeyRing { get; set; }

    public Func<string, long?> AvailableFreeSpace { get; set; } = _ => long.MaxValue;

    public DateTimeOffset UtcNow { get; set; } = Now;

    public static BackupOptions Options(string? directory = null, bool allowSameDisk = false) =>
        new(directory, skipBeforeMigration: false, allowSameDisk);

    public DatabaseBackupWriter Writer(string? directory = null, bool allowSameDisk = false)
    {
        KeyManagementOptions keyManagement = new()
        {
            XmlRepository = KeyRing ?? new FileSystemXmlRepository(new DirectoryInfo(KeyRingDirectory), NullLoggerFactory.Instance),
        };

        return new DatabaseBackupWriter(
            Options(directory, allowSameDisk),
            Microsoft.Extensions.Options.Options.Create(keyManagement),
            new FixedTime(this),
            AvailableFreeSpace,
            Logger);
    }

    public SqliteConnection OpenDatabase(string? file = null)
    {
        SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = file ?? DatabaseFile, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    public static void Execute(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // Test-only constant SQL.
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    public static object? Scalar(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // Test-only constant SQL.
        command.CommandText = sql;
#pragma warning restore CA2100
        return command.ExecuteScalar();
    }

    public void Dispose()
    {
        _live.Dispose();
        SqliteConnection.ClearAllPools();
        _root.Delete(recursive: true);
    }

    private sealed class FixedTime(BackupScene scene) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => scene.UtcNow;
    }
}
