namespace Foundry.Shared;

/// <summary>The database backup banner as the dashboard shows it.</summary>
public interface IDatabaseBackupStatus
{
    /// <summary>The banner's text, built by the server, or <see langword="null"/> when there is nothing to show.</summary>
    string? Message { get; }
}
