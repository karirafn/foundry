namespace Foundry.WebApi.Persistence;

/// <summary>
/// The three operator settings of the database backup. All are read before the database is migrated, so they are
/// bootstrap configuration rather than Global Settings (ADR 0080); retention, the free-space margin and the tick are
/// code constants.
/// </summary>
internal sealed record BackupOptions
{
    public const string DirectoryKey = "Backup:Directory";
    public const string SkipBeforeMigrationKey = "Backup:SkipBeforeMigration";
    public const string AllowSameDiskKey = "Backup:AllowSameDisk";

    public BackupOptions(string? directory, bool skipBeforeMigration, bool allowSameDisk)
    {
        if (directory is not null && !Path.IsPathFullyQualified(directory))
        {
            throw new InvalidOperationException($"{DirectoryKey} must be a fully qualified path, but is '{directory}'.");
        }

        Directory = directory;
        SkipBeforeMigration = skipBeforeMigration;
        AllowSameDisk = allowSameDisk;
    }

    /// <summary>The configured backup directory, or <see langword="null"/> for <c>backups/</c> beside the database.</summary>
    public string? Directory { get; }

    public bool SkipBeforeMigration { get; }

    /// <summary>The operator accepts backups on the database's own volume, so the dashboard does not warn about it.</summary>
    public bool AllowSameDisk { get; }

    public static BackupOptions FromConfiguration(IConfiguration configuration)
    {
        string? directory = configuration[DirectoryKey];

        return new BackupOptions(
            string.IsNullOrWhiteSpace(directory) ? null : directory,
            ReadBoolean(configuration, SkipBeforeMigrationKey),
            ReadBoolean(configuration, AllowSameDiskKey));
    }

    private static bool ReadBoolean(IConfiguration configuration, string key)
    {
        string? value = configuration[key];

        bool result = false;
        if (!string.IsNullOrWhiteSpace(value) && !bool.TryParse(value, out result))
        {
            throw new InvalidOperationException($"{key} must be 'true' or 'false', but is '{value}'.");
        }

        return result;
    }
}
