using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Shared.Persistence.DatabaseBackupWriterTests;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Persistence.DailyDatabaseBackupServiceTests;

public sealed class TickAsync : IDisposable
{
    private const string FailedMessage =
        "The last database backup failed. Foundry tries again every hour; the log has the cause.";

    private const string SameDiskMessage =
        "Database backups are on the same disk as the database, so losing that disk loses both. Set Backup:Directory to another disk.";

    private readonly BackupScene _scene = new();
    private readonly DatabaseBackupStatus _status = new();
    private readonly CapturingSystemNotificationBroadcaster _broadcaster = new();
    private readonly CapturingLogger<DailyDatabaseBackupService> _logger = new();
    private ISystemNotificationBroadcaster? _broadcasterOverride;
    private IEnumerable<string> _mountPoints = ["/"];

    public void Dispose() => _scene.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WhenNoDailyBackupCarriesTodaysUtcDate_ItWritesOne()
    {
        // Arrange
        string backups = _scene.ConfiguredBackupDirectoryCreated();
        Directory.CreateDirectory(Path.Combine(backups, "20261227T235959Z-daily"));
        Directory.CreateDirectory(Path.Combine(backups, "20261228T080000Z-pre-migration"));

        // Act
        await Service(_scene.DatabaseFile, backups).TickForTest(Ct);

        // Assert
        Directory.Exists(Path.Combine(backups, "20261228T093015Z-daily")).ShouldBeTrue();
    }

    [Fact]
    public async Task WhenADailyBackupCarriesTodaysUtcDate_ItWritesNone()
    {
        // Arrange
        string backups = _scene.ConfiguredBackupDirectoryCreated();
        Directory.CreateDirectory(Path.Combine(backups, "20261228T000001Z-daily"));

        // Act
        await Service(_scene.DatabaseFile, backups).TickForTest(Ct);

        // Assert
        Directory.GetDirectories(backups).Select(Path.GetFileName).ShouldBe(["20261228T000001Z-daily"]);
    }

    [Fact]
    public async Task WhenOnlyAnInterruptedDailyBackupCarriesTodaysDate_ItWritesOne()
    {
        // Arrange
        string backups = _scene.ConfiguredBackupDirectoryCreated();
        Directory.CreateDirectory(Path.Combine(backups, "20261228T000001Z-daily.partial"));

        // Act
        await Service(_scene.DatabaseFile, backups).TickForTest(Ct);

        // Assert
        Directory.GetDirectories(backups).Select(Path.GetFileName).ShouldBe(["20261228T093015Z-daily"]);
    }

    [Fact]
    public async Task WhenTheBackupFails_TheTickThrowsNamingTheDirectoryAndTheCause()
    {
        // Arrange
        string missing = _scene.ConfiguredBackupDirectory;

        // Act
        InvalidOperationException thrown = await Should.ThrowAsync<InvalidOperationException>(
            () => Service(_scene.DatabaseFile, missing).TickForTest(Ct));

        // Assert
        thrown.Message.ShouldBe(
            $"The daily backup to '{missing}' failed: The configured directory does not exist. "
            + "Foundry does not create it, so that an unmounted drive is noticed.");
    }

    [Fact]
    public async Task WhenTheDatabaseIsInMemory_ItWritesNothing()
    {
        // Arrange
        string backups = _scene.ConfiguredBackupDirectoryCreated();

        // Act
        await Service(":memory:", backups).TickForTest(Ct);

        // Assert
        Directory.GetFileSystemEntries(backups).ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheBackupFails_TheStatusReportsTheFailure()
    {
        // Act
        await Should.ThrowAsync<InvalidOperationException>(
            () => Service(_scene.DatabaseFile, _scene.ConfiguredBackupDirectory).TickForTest(Ct));

        // Assert
        _status.Message.ShouldBe(FailedMessage);
    }

    [Fact]
    public async Task WhenTheBackupFails_ItBroadcastsTheFailure()
    {
        // Act
        await Should.ThrowAsync<InvalidOperationException>(
            () => Service(_scene.DatabaseFile, _scene.ConfiguredBackupDirectory).TickForTest(Ct));

        // Assert
        _broadcaster.SentNotifications.ShouldBe([new SystemNotification("database-backup", true, FailedMessage)]);
    }

    [Fact]
    public async Task WhenABackupSucceedsAfterAFailure_TheFailureClearsAndTheClearingIsBroadcast()
    {
        // Arrange
        DailyDatabaseBackupService service = Service(_scene.DatabaseFile, _scene.ConfiguredBackupDirectory, onSameVolume: false);
        await Should.ThrowAsync<InvalidOperationException>(() => service.TickForTest(Ct));
        _scene.ConfiguredBackupDirectoryCreated();

        // Act
        await service.TickForTest(Ct);

        // Assert
        _status.Message.ShouldBeNull();
        _broadcaster.SentNotifications[^1].ShouldBe(new SystemNotification("database-backup", false, string.Empty));
    }

    [Fact]
    public async Task WhenTheBackupFailsOnTheDatabasesOwnVolume_OnlyTheFailureIsReported()
    {
        // Act
        await Should.ThrowAsync<InvalidOperationException>(
            () => Service(_scene.DatabaseFile, _scene.ConfiguredBackupDirectory, onSameVolume: true).TickForTest(Ct));

        // Assert
        _status.Message.ShouldBe(FailedMessage);
    }

    [Fact]
    public async Task WhenTheDefaultBackupDirectoryIsOnTheDatabasesVolume_TheStatusReportsTheSameDisk()
    {
        // Act
        await Service(_scene.DatabaseFile, backupDirectory: null, onSameVolume: true).TickForTest(Ct);

        // Assert
        _status.Message.ShouldBe(SameDiskMessage);
        _broadcaster.SentNotifications.ShouldBe([new SystemNotification("database-backup", true, SameDiskMessage)]);
    }

    [Fact]
    public async Task WhenTheBackupDirectoryIsOnAnotherVolume_TheStatusHasNoMessage()
    {
        // Arrange
        string backups = _scene.ConfiguredBackupDirectoryCreated();

        // Act
        await Service(_scene.DatabaseFile, backups, onSameVolume: false).TickForTest(Ct);

        // Assert
        _status.Message.ShouldBeNull();
    }

    [Fact]
    public async Task WhenSameDiskIsAllowed_TheStatusHasNoMessage()
    {
        // Act
        await Service(_scene.DatabaseFile, backupDirectory: null, onSameVolume: true, allowSameDisk: true).TickForTest(Ct);

        // Assert
        _status.Message.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTheVolumeCannotBeDetermined_TheStatusHasNoMessage()
    {
        // Arrange
        _mountPoints = [];

        // Act
        await Service(_scene.DatabaseFile, backupDirectory: null).TickForTest(Ct);

        // Assert
        _status.Message.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTodaysBackupAlreadyExists_TheVolumeIsStillEvaluated()
    {
        // Arrange
        Directory.CreateDirectory(Path.Combine(_scene.DefaultBackupDirectory, "20261228T000001Z-daily"));

        // Act
        await Service(_scene.DatabaseFile, backupDirectory: null, onSameVolume: true).TickForTest(Ct);

        // Assert
        _status.Message.ShouldBe(SameDiskMessage);
    }

    [Fact]
    public async Task WhenTheMessageIsUnchanged_ItBroadcastsNothing()
    {
        // Arrange
        DailyDatabaseBackupService service = Service(_scene.DatabaseFile, backupDirectory: null, onSameVolume: true);
        await service.TickForTest(Ct);

        // Act
        await service.TickForTest(Ct);

        // Assert
        _broadcaster.SentNotifications.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WhenTheBroadcastFails_TheTickSucceedsAndLogsAWarning()
    {
        // Arrange
        _broadcasterOverride = new FailingBroadcaster();

        // Act
        await Service(_scene.DatabaseFile, backupDirectory: null, onSameVolume: true).TickForTest(Ct);

        // Assert
        _status.Message.ShouldBe(SameDiskMessage);
        _logger.Entries.ShouldContain(entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    [Fact]
    public async Task WhenTheDatabaseIsInMemory_TheStatusHasNoMessage()
    {
        // Act
        await Service(":memory:", backupDirectory: null, onSameVolume: true).TickForTest(Ct);

        // Assert
        _status.Message.ShouldBeNull();
        _broadcaster.SentNotifications.ShouldBeEmpty();
    }

    private DailyDatabaseBackupService Service(
        string dataSource,
        string? backupDirectory,
        bool? onSameVolume = null,
        bool allowSameDisk = false)
    {
        if (onSameVolume is bool same)
        {
            // The database's own directory is a mount point unless the backups share its volume.
            _mountPoints = same ? ["/"] : ["/", _scene.DataDirectory];
        }

        ServiceCollection services = new();
        services.AddDbContext<FoundryDbContext>(options => options.UseSqlite($"Data Source={dataSource}"));
        ServiceProvider provider = services.BuildServiceProvider();

        IEnumerable<string> mountPoints = _mountPoints;
        return new DailyDatabaseBackupService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            _scene.Writer(backupDirectory, allowSameDisk),
            BackupScene.Options(backupDirectory, allowSameDisk),
            new VolumeResolver(() => mountPoints),
            _status,
            _broadcasterOverride ?? _broadcaster,
            new FixedTime(_scene.UtcNow),
            _logger);
    }

    private sealed class FailingBroadcaster : ISystemNotificationBroadcaster
    {
        public Task SendAsync(SystemNotification notification, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The hub is down.");
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
