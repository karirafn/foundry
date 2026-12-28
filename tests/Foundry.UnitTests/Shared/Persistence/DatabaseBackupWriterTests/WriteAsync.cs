using System.Runtime.Versioning;
using System.Xml.Linq;

using Foundry.WebApi.Persistence;

using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Persistence.DatabaseBackupWriterTests;

public sealed class WriteAsync : IDisposable
{
    private readonly BackupScene _scene = new();

    public void Dispose() => _scene.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WhenTheBackupCompletes_ItIsNamedByUtcTimeAndKind()
    {
        // Act
        string written = await _scene.Writer(_scene.ConfiguredBackupDirectoryCreated()).WriteAsync(_scene.DatabaseFile, BackupKind.PreMigration, Ct);

        // Assert
        written.ShouldBe(Path.Combine(_scene.ConfiguredBackupDirectory, "20261228T093015Z-pre-migration"));
        Directory.GetDirectories(_scene.ConfiguredBackupDirectory).ShouldBe([written]);
    }

    [Fact]
    public async Task WhenTheBackupCompletes_ItHoldsTheDatabaseAndEveryXmlFileOfTheKeyRingOnly()
    {
        // Arrange
        await File.WriteAllTextAsync(Path.Combine(_scene.KeyRingDirectory, "key-1.xml"), "<key id='1'/>", Ct);
        await File.WriteAllTextAsync(Path.Combine(_scene.KeyRingDirectory, "key-2.xml"), "<key id='2'/>", Ct);
        await File.WriteAllTextAsync(Path.Combine(_scene.KeyRingDirectory, "notes.txt"), "not a key", Ct);
        await File.WriteAllTextAsync(Path.Combine(_scene.DataDirectory, "access-key"), "secret", Ct);

        // Act
        string written = await _scene.Writer().WriteAsync(_scene.DatabaseFile, BackupKind.Daily, Ct);

        // Assert
        Directory.GetFileSystemEntries(written).Select(Path.GetFileName).Order(StringComparer.Ordinal).ShouldBe(["dp-keys", "foundry.db"]);
        Directory.GetFiles(Path.Combine(written, "dp-keys")).Select(Path.GetFileName).Order(StringComparer.Ordinal).ShouldBe(["key-1.xml", "key-2.xml"]);
        (await File.ReadAllTextAsync(Path.Combine(written, "dp-keys", "key-2.xml"), Ct)).ShouldBe("<key id='2'/>");
    }

    [Fact]
    public async Task WhenTheBackupCompletes_TheCopyHoldsTheRowsInWalMode()
    {
        // Act
        string written = await _scene.Writer().WriteAsync(_scene.DatabaseFile, BackupKind.Daily, Ct);

        // Assert
        using SqliteConnection copy = _scene.OpenDatabase(Path.Combine(written, "foundry.db"));
        BackupScene.Scalar(copy, "SELECT COUNT(*) FROM items;").ShouldBe(2L);
        BackupScene.Scalar(copy, "PRAGMA journal_mode;").ShouldBe("wal");
    }

    [Fact]
    public async Task WhenOtherConnectionsWrite_TheirWritesSucceedAndTheCopyIsOneSnapshot()
    {
        // Arrange
        using SqliteConnection seed = _scene.OpenDatabase();
        BackupScene.Execute(seed, "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 50000) "
            + "INSERT INTO items (grp, value) SELECT -i, hex(randomblob(64)) FROM n, (SELECT 1 UNION ALL SELECT 2);");
        using CancellationTokenSource stop = new();
        int groupsWritten = 0;
        Task writer = Task.Run(() =>
        {
            using SqliteConnection connection = _scene.OpenDatabase();
            while (!stop.IsCancellationRequested)
            {
                int group = Interlocked.Increment(ref groupsWritten);
                using SqliteTransaction transaction = connection.BeginTransaction();
                BackupScene.Execute(connection, $"INSERT INTO items (grp, value) VALUES ({group}, 'a'), ({group}, 'b');");
                transaction.Commit();
            }
        }, Ct);

        // Act
        string written = await _scene.Writer().WriteAsync(_scene.DatabaseFile, BackupKind.Daily, Ct);
        await stop.CancelAsync();
        await writer;

        // Assert
        groupsWritten.ShouldBeGreaterThan(0);
        using SqliteConnection copy = _scene.OpenDatabase(Path.Combine(written, "foundry.db"));
        BackupScene.Scalar(copy, "SELECT COUNT(*) FROM (SELECT grp FROM items GROUP BY grp HAVING COUNT(*) <> 2);").ShouldBe(0L);
    }

    [Fact]
    public async Task WhenNoDirectoryIsConfigured_ItCreatesBackupsBesideTheDatabase()
    {
        // Act
        string written = await _scene.Writer().WriteAsync(_scene.DatabaseFile, BackupKind.Daily, Ct);

        // Assert
        Path.GetDirectoryName(written).ShouldBe(_scene.DefaultBackupDirectory);
    }

    [Fact]
    public async Task WhenTheConfiguredDirectoryIsMissing_ItFailsNamingItAndDoesNotCreateIt()
    {
        // Act
        InvalidOperationException thrown = await Should.ThrowAsync<InvalidOperationException>(
            () => _scene.Writer(_scene.ConfiguredBackupDirectory).WriteAsync(_scene.DatabaseFile, BackupKind.Daily, Ct));

        // Assert
        thrown.Message.ShouldStartWith($"The daily backup to '{_scene.ConfiguredBackupDirectory}' failed: The configured directory does not exist.");
        Directory.Exists(_scene.ConfiguredBackupDirectory).ShouldBeFalse();
    }

    [Fact]
    public async Task WhenAnInterruptedBackupWasLeft_ItIsDeletedAndOtherNamesAreKept()
    {
        // Arrange
        string backups = _scene.ConfiguredBackupDirectoryCreated();
        string interrupted = Directory.CreateDirectory(Path.Combine(backups, "20261227T010000Z-daily.partial")).FullName;
        string unrelated = Directory.CreateDirectory(Path.Combine(backups, "my-own-copy.partial")).FullName;

        // Act
        await _scene.Writer(backups).WriteAsync(_scene.DatabaseFile, BackupKind.Daily, Ct);

        // Assert
        Directory.Exists(interrupted).ShouldBeFalse();
        Directory.Exists(unrelated).ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTheCopyFails_ItsPartialDirectoryIsDeletedAndTheMessageNamesTheDirectory()
    {
        // Arrange
        string backups = _scene.ConfiguredBackupDirectoryCreated();
        string notADatabase = Path.Combine(_scene.DataDirectory, "broken.db");
        await File.WriteAllTextAsync(notADatabase, new string('x', 4096), Ct);

        // Act
        InvalidOperationException thrown = await Should.ThrowAsync<InvalidOperationException>(
            () => _scene.Writer(backups).WriteAsync(notADatabase, BackupKind.Daily, Ct));

        // Assert
        thrown.Message.ShouldStartWith($"The daily backup to '{backups}' failed: ");
        Directory.GetFileSystemEntries(backups).ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheKeyRingCopyFailsAfterTheDatabaseCopy_NoBackupIsLeft()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a symbolic link needs privileges on Windows.");

        // Arrange
        string backups = _scene.ConfiguredBackupDirectoryCreated();
        File.CreateSymbolicLink(Path.Combine(_scene.KeyRingDirectory, "dangling.xml"), Path.Combine(_scene.KeyRingDirectory, "missing"));

        // Act
        InvalidOperationException thrown = await Should.ThrowAsync<InvalidOperationException>(
            () => _scene.Writer(backups).WriteAsync(_scene.DatabaseFile, BackupKind.Daily, Ct));

        // Assert
        thrown.InnerException.ShouldBeOfType<FileNotFoundException>();
        Directory.GetFileSystemEntries(backups).ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheVolumeHasTooLittleFreeSpace_ItFailsBeforeWritingAndStatesTheBytes()
    {
        // Arrange
        string backups = _scene.ConfiguredBackupDirectoryCreated();
        long databaseBytes = new FileInfo(_scene.DatabaseFile).Length + new FileInfo(_scene.DatabaseFile + "-wal").Length;
        long needed = databaseBytes + (1L << 30);
        _scene.AvailableFreeSpace = _ => needed - 1;

        // Act
        InvalidOperationException thrown = await Should.ThrowAsync<InvalidOperationException>(
            () => _scene.Writer(backups).WriteAsync(_scene.DatabaseFile, BackupKind.Daily, Ct));

        // Assert
        thrown.Message.ShouldEndWith($"Backup needs {needed} bytes free in {backups} but only {needed - 1} are available.");
        Directory.GetFileSystemEntries(backups).ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheVolumeHasExactlyTheNeededSpace_ItWrites()
    {
        // Arrange
        long needed = new FileInfo(_scene.DatabaseFile).Length + new FileInfo(_scene.DatabaseFile + "-wal").Length + (1L << 30);
        _scene.AvailableFreeSpace = _ => needed;

        // Act / Assert
        await Should.NotThrowAsync(() => _scene.Writer().WriteAsync(_scene.DatabaseFile, BackupKind.Daily, Ct));
    }

    [Fact]
    public async Task WhenFreeSpaceCannotBeRead_ItWrites()
    {
        // Arrange
        _scene.AvailableFreeSpace = _ => null;

        // Act / Assert
        await Should.NotThrowAsync(() => _scene.Writer().WriteAsync(_scene.DatabaseFile, BackupKind.Daily, Ct));
    }

    [Fact]
    public async Task WhenTheKeyRingIsNotFileBased_ItHoldsTheDatabaseOnlyAndWarns()
    {
        // Arrange
        _scene.KeyRing = new InMemoryRepository();
        DatabaseBackupWriter writer = _scene.Writer();

        // Act
        string written = await writer.WriteAsync(_scene.DatabaseFile, BackupKind.Daily, Ct);

        // Assert
        Directory.GetFileSystemEntries(written).Select(Path.GetFileName).ShouldBe(["foundry.db"]);
        _scene.Logger.Entries.ShouldContain(entry => entry.Level == LogLevel.Warning && entry.Message.Contains("not file-based", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhenTheKeyRingDirectoryIsMissing_ItHoldsAnEmptyKeyDirectory()
    {
        // Arrange
        Directory.Delete(_scene.KeyRingDirectory);

        // Act
        string written = await _scene.Writer().WriteAsync(_scene.DatabaseFile, BackupKind.Daily, Ct);

        // Assert
        Directory.GetFileSystemEntries(Path.Combine(written, "dp-keys")).ShouldBeEmpty();
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task OnUnix_DirectoriesAreOwnerOnlyAndFilesOwnerReadWrite()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no Unix file modes.");

        // Arrange
        await File.WriteAllTextAsync(Path.Combine(_scene.KeyRingDirectory, "key-1.xml"), "<key/>", Ct);

        // Act
        string written = await _scene.Writer().WriteAsync(_scene.DatabaseFile, BackupKind.Daily, Ct);

        // Assert
        const UnixFileMode Directory700 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        const UnixFileMode File600 = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.GetUnixFileMode(_scene.DefaultBackupDirectory).ShouldBe(Directory700);
        File.GetUnixFileMode(written).ShouldBe(Directory700);
        File.GetUnixFileMode(Path.Combine(written, "dp-keys")).ShouldBe(Directory700);
        File.GetUnixFileMode(Path.Combine(written, "foundry.db")).ShouldBe(File600);
        File.GetUnixFileMode(Path.Combine(written, "dp-keys", "key-1.xml")).ShouldBe(File600);
    }

    [Fact]
    public async Task WhenABackupCompletes_TheNewestSevenDailyAndThreePreMigrationStayAndOtherNamesAreKept()
    {
        // Arrange
        string backups = _scene.ConfiguredBackupDirectoryCreated();
        string[] olderDaily = [.. Enumerable.Range(1, 8).Select(day => $"202612{day:00}T120000Z-daily")];
        string[] olderPreMigration = [.. Enumerable.Range(1, 4).Select(day => $"202611{day:00}T120000Z-pre-migration")];
        foreach (string name in olderDaily.Concat(olderPreMigration).Append("keep-me").Append("20261101T120000Z-weekly"))
        {
            Directory.CreateDirectory(Path.Combine(backups, name));
        }

        // Act
        string written = await _scene.Writer(backups).WriteAsync(_scene.DatabaseFile, BackupKind.Daily, Ct);

        // Assert
        Directory.GetDirectories(backups).Select(Path.GetFileName).Order(StringComparer.Ordinal).ShouldBe(
        [
            "20261101T120000Z-weekly",
            "20261102T120000Z-pre-migration",
            "20261103T120000Z-pre-migration",
            "20261104T120000Z-pre-migration",
            "20261203T120000Z-daily",
            "20261204T120000Z-daily",
            "20261205T120000Z-daily",
            "20261206T120000Z-daily",
            "20261207T120000Z-daily",
            "20261208T120000Z-daily",
            "20261228T093015Z-daily",
            "keep-me",
        ]);
        Path.GetFileName(written).ShouldBe("20261228T093015Z-daily");
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task WhenAnExpiredBackupCannotBeDeleted_ItWarnsAndTheBackupSucceeds()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "Needs Unix modes that bind the current user.");

        // Arrange
        string backups = _scene.ConfiguredBackupDirectoryCreated();
        for (int day = 1; day <= 3; day++)
        {
            Directory.CreateDirectory(Path.Combine(backups, $"202611{day:00}T120000Z-pre-migration"));
        }

        string locked = Directory.CreateDirectory(Path.Combine(backups, "20261001T120000Z-pre-migration", "locked")).FullName;
        await File.WriteAllTextAsync(Path.Combine(locked, "file"), "x", Ct);
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            // Act
            string written = await _scene.Writer(backups).WriteAsync(_scene.DatabaseFile, BackupKind.Daily, Ct);

            // Assert
            Directory.Exists(written).ShouldBeTrue();
            _scene.Logger.Entries.ShouldContain(entry => entry.Level == LogLevel.Warning
                && entry.Message.Contains("20261001T120000Z-pre-migration", StringComparison.Ordinal));
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private sealed class InMemoryRepository : IXmlRepository
    {
        public IReadOnlyCollection<XElement> GetAllElements() => [];

        public void StoreElement(XElement element, string friendlyName)
        {
        }
    }
}
