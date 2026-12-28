namespace Foundry.WebApi.Persistence;

/// <summary>
/// The two operator settings of the database backup. Both are read before the database is migrated, so they are
/// bootstrap configuration rather than Global Settings (ADR 0080); retention, the free-space margin and the tick are
/// code constants.
/// </summary>
internal sealed record BackupOptions
{
    public const string DirectoryKey = "Backup:Directory";
    public const string SkipBeforeMigrationKey = "Backup:SkipBeforeMigration";

    public BackupOptions(string? directory, bool skipBeforeMigration)
    {
        if (directory is not null && !Path.IsPathFullyQualified(directory))
        {
            throw new InvalidOperationException($"{DirectoryKey} must be a fully qualified path, but is '{directory}'.");
        }

        Directory = directory;
        SkipBeforeMigration = skipBeforeMigration;
    }

    /// <summary>The configured backup directory, or <see langword="null"/> for <c>backups/</c> beside the database.</summary>
    public string? Directory { get; }

    public bool SkipBeforeMigration { get; }

    public static BackupOptions FromConfiguration(IConfiguration configuration)
    {
        string? directory = configuration[DirectoryKey];
        string? skip = configuration[SkipBeforeMigrationKey];

        bool skipBeforeMigration = false;
        if (!string.IsNullOrWhiteSpace(skip) && !bool.TryParse(skip, out skipBeforeMigration))
        {
            throw new InvalidOperationException($"{SkipBeforeMigrationKey} must be 'true' or 'false', but is '{skip}'.");
        }

        return new BackupOptions(string.IsNullOrWhiteSpace(directory) ? null : directory, skipBeforeMigration);
    }
}
