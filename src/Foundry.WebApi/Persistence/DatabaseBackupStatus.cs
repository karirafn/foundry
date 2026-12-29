using Foundry.Shared;

namespace Foundry.WebApi.Persistence;

internal static class DatabaseBackupNotification
{
    public const string Category = "database-backup";

    public const string FailedMessage =
        "The last database backup failed. Foundry tries again every hour; the log has the cause.";

    public const string SameDiskMessage =
        "Database backups are on the same disk as the database, so losing that disk loses both. Set Backup:Directory to another disk.";
}

/// <param name="LastBackupFailed">The last daily backup attempt failed.</param>
/// <param name="OnDatabaseVolume">The backup directory is on the database file's volume and the operator has not accepted it.</param>
internal sealed record DatabaseBackupState(bool LastBackupFailed, bool OnDatabaseVolume)
{
    public static DatabaseBackupState None { get; } = new(LastBackupFailed: false, OnDatabaseVolume: false);

    /// <summary>A failure outranks the disk warning, because it needs attention first.</summary>
    public string? Message => this switch
    {
        { LastBackupFailed: true } => DatabaseBackupNotification.FailedMessage,
        { OnDatabaseVolume: true } => DatabaseBackupNotification.SameDiskMessage,
        _ => null,
    };
}

/// <summary>
/// Written by <see cref="DailyDatabaseBackupService"/>'s tick and read by request threads, so the state is one
/// immutable record swapped whole.
/// </summary>
internal sealed class DatabaseBackupStatus : IDatabaseBackupStatus
{
    private volatile DatabaseBackupState _state = DatabaseBackupState.None;

    public string? Message => _state.Message;

    internal DatabaseBackupState State
    {
        get => _state;
        set => _state = value;
    }
}
