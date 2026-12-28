using Foundry.UnitTests.Shared.Persistence.DatabaseBackupWriterTests;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Persistence.DailyDatabaseBackupServiceTests;

public sealed class TickAsync : IDisposable
{
    private readonly BackupScene _scene = new();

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

    private DailyDatabaseBackupService Service(string dataSource, string backupDirectory)
    {
        ServiceCollection services = new();
        services.AddDbContext<FoundryDbContext>(options => options.UseSqlite($"Data Source={dataSource}"));
        ServiceProvider provider = services.BuildServiceProvider();

        return new DailyDatabaseBackupService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            _scene.Writer(backupDirectory),
            new FixedTime(_scene.UtcNow),
            NullLogger<DailyDatabaseBackupService>.Instance);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
