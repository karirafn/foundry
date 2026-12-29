using Foundry.Shared;
using Foundry.Shared.Infrastructure;

namespace Foundry.WebApi.Persistence;

/// <summary>
/// Writes one daily Database Backup per UTC date. It checks at startup and every hour rather than at a fixed time,
/// because the host is often off overnight and should catch up as soon as it starts. Each check also records whether
/// the last backup failed and whether backups share the database's volume, for the dashboard's banner.
/// </summary>
internal sealed partial class DailyDatabaseBackupService(
    IServiceScopeFactory scopeFactory,
    DatabaseBackupWriter writer,
    BackupOptions options,
    VolumeResolver volumes,
    DatabaseBackupStatus status,
    ISystemNotificationBroadcaster broadcaster,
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

        DatabaseBackupState next = status.State with { OnDatabaseVolume = IsOnDatabaseVolume(databaseFile) };

        DateOnly today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        if (!writer.HasDailyBackupOn(databaseFile, today))
        {
            try
            {
                await writer.WriteAsync(databaseFile, BackupKind.Daily, cancellationToken);
                next = next with { LastBackupFailed = false };
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // Rethrown so that PeriodicBackgroundService logs the cause.
                await PublishAsync(next with { LastBackupFailed = true }, cancellationToken);
                throw;
            }
        }

        await PublishAsync(next, cancellationToken);
    }

    private bool IsOnDatabaseVolume(string databaseFile) =>
        !options.AllowSameDisk
        && volumes.Compare(databaseFile, writer.ResolveBackupDirectory(databaseFile)) == VolumeComparison.Same;

    private async Task PublishAsync(DatabaseBackupState next, CancellationToken cancellationToken)
    {
        string? previous = status.Message;
        status.State = next;

        string? message = next.Message;
        if (message == previous)
        {
            return;
        }

        try
        {
            await broadcaster.SendAsync(
                new SystemNotification(DatabaseBackupNotification.Category, IsActive: message is not null, Message: message ?? string.Empty),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Swallowed: the dashboard re-seeds the banner from /api/system/status on load and on reconnect.
            LogBroadcastFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not broadcast the database backup status.")]
    private partial void LogBroadcastFailed(Exception exception);
}
