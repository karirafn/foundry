using Foundry.IntegrationTests.Smoke;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Startup;

/// <summary>Verifies that the composed host writes its daily backup at startup into the configured directory.</summary>
public sealed class DailyBackupStartupTests : IAsyncDisposable
{
    private readonly ComposedHostBoundaries _boundaries = new();
    private readonly FoundryWebAppFactory _factory;

    public DailyBackupStartupTests()
    {
        _factory = _boundaries.CreateHost();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await ((IAsyncDisposable)_factory).DisposeAsync();
        _boundaries.Dispose();
    }

    [Fact]
    public async Task WhenTheHostStarts_ItWritesADailyBackupHoldingTheDatabase()
    {
        // Arrange
        CancellationToken ct = TestContext.Current.CancellationToken;
        string backups = _factory.BackupDirectory!.FullName;

        // Act
        _ = _factory.Services;

        // Assert
        await Eventually.WaitUntilAsync(
            () => Task.FromResult(Directory.GetDirectories(backups, "*-daily").Length == 1),
            TimeSpan.FromMinutes(1),
            "the daily backup service writes its startup backup",
            () => Task.FromResult(string.Join(", ", Directory.GetFileSystemEntries(backups))),
            ct);
        string backup = Directory.GetDirectories(backups, "*-daily").ShouldHaveSingleItem();
        File.Exists(Path.Combine(backup, "foundry.db")).ShouldBeTrue();
    }
}
