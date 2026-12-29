using System.Net;
using System.Net.Http.Json;

using Foundry.Modules.Workers.Features.DockerAvailability;
using Foundry.WebApi.Persistence;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Workers.Health.GetSystemStatusTests;

/// <summary>
/// <c>GET /api/system/status</c> seeds the database backup banner from what the daily backup check recorded, so a
/// fresh page load shows it without waiting for a broadcast.
/// </summary>
public sealed class WhenADatabaseBackupNeedsAttention : IAsyncDisposable
{
    private readonly DirectoryInfo _missingParent = Directory.CreateTempSubdirectory("foundry-backup-target-");
    private FoundryWebAppFactory? _factory;

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        _missingParent.Delete(recursive: true);
    }

    [Fact]
    public async Task WhenNoCheckHasRun_ReturnsNoMessage()
    {
        // Arrange
        _factory = Factory(settings: null);

        // Act
        SystemStatus status = await GetStatusAsync();

        // Assert
        status.DatabaseBackupMessage.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTheConfiguredDirectoryIsMissing_ReturnsTheFailureCopy()
    {
        // Arrange
        string missing = Path.Combine(_missingParent.FullName, "unmounted");
        _factory = Factory(new Dictionary<string, string> { ["Backup:Directory"] = missing });
        await Should.ThrowAsync<InvalidOperationException>(() => TickAsync());

        // Act
        SystemStatus status = await GetStatusAsync();

        // Assert
        status.DatabaseBackupMessage.ShouldBe(
            "The last database backup failed. Foundry tries again every hour; the log has the cause.");
    }

    [Fact]
    public async Task WhenBackupsGoBesideTheDatabase_ReturnsTheSameDiskCopy()
    {
        // Arrange
        _factory = Factory(settings: null);
        await TickAsync();

        // Act
        SystemStatus status = await GetStatusAsync();

        // Assert
        status.DatabaseBackupMessage.ShouldBe(
            "Database backups are on the same disk as the database, so losing that disk loses both. Set Backup:Directory to another disk.");
    }

    [Fact]
    public async Task WhenSameDiskIsAllowed_ReturnsNoMessage()
    {
        // Arrange
        _factory = Factory(new Dictionary<string, string> { ["Backup:AllowSameDisk"] = "true" });
        await TickAsync();

        // Act
        SystemStatus status = await GetStatusAsync();

        // Assert
        status.DatabaseBackupMessage.ShouldBeNull();
    }

    private static FoundryWebAppFactory Factory(IReadOnlyDictionary<string, string>? settings) =>
        FoundryWebAppFactory.WithEmptyFileDatabase(settings, services =>
        {
            // One mounted file system, so the database and its backups share a volume on any test machine.
            services.RemoveAll<VolumeResolver>();
            services.AddSingleton(new VolumeResolver(() => ["/"]));

            // Hosted services do not run in this host; a plain singleton lets the test drive one check.
            services.AddSingleton<DailyDatabaseBackupService>();
        });

    private Task TickAsync()
    {
        DailyDatabaseBackupService service = _factory!.Services.GetRequiredService<DailyDatabaseBackupService>();
        return service.TickForTest(TestContext.Current.CancellationToken);
    }

    private async Task<SystemStatus> GetStatusAsync()
    {
        using HttpClient client = _factory!.CreateClient();
        HttpResponseMessage response = await client.GetAsync(
            new Uri("/api/system/status", UriKind.Relative),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        SystemStatus? status = await response.Content.ReadFromJsonAsync<SystemStatus>(
            TestContext.Current.CancellationToken);
        status.ShouldNotBeNull();
        return status;
    }
}
