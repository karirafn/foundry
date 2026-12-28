using Foundry.Shared.Infrastructure;

namespace Foundry.WebApi.Persistence;

/// <summary>
/// Writes one daily Database Backup per UTC date. It checks at startup and every hour rather than at a fixed time,
/// because the host is often off overnight and should catch up as soon as it starts.
/// </summary>
internal sealed class DailyDatabaseBackupService(
    IServiceScopeFactory scopeFactory,
    DatabaseBackupWriter writer,
    TimeProvider timeProvider,
    ILogger<DailyDatabaseBackupService> logger) : PeriodicBackgroundService(logger)
{
    internal static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override TimeSpan TickInterval => Interval;

    protected override bool RunTickOnStartup => true;

    protected override string ServiceName => nameof(DailyDatabaseBackupService);

    internal Task TickForTest(CancellationToken cancellationToken) => TickAsync(cancellationToken);

    protected override async Task TickAsync(CancellationToken cancellationToken)
    {
        string? databaseFile;
        await using (AsyncServiceScope scope = scopeFactory.CreateAsyncScope())
        {
            databaseFile = DatabaseBackupWriter.ResolveDatabaseFile(scope.ServiceProvider.GetRequiredService<FoundryDbContext>().Database);
        }

        if (databaseFile is null)
        {
            return;
        }

        DateOnly today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        if (writer.HasDailyBackupOn(databaseFile, today))
        {
            return;
        }

        await writer.WriteAsync(databaseFile, BackupKind.Daily, cancellationToken);
    }
}
