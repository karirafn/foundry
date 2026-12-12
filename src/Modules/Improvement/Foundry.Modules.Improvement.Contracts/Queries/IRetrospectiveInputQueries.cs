namespace Foundry.Modules.Improvement.Contracts.Queries;

public interface IRetrospectiveInputQueries
{
    /// <summary>
    /// The input of the retrospective for <paramref name="auditId"/>, as it was fixed when the audit opened;
    /// <see langword="null"/> when no such audit exists or it has already ended.
    /// </summary>
    Task<RetrospectiveInput?> GetRetrospectiveInputAsync(Guid auditId, CancellationToken cancellationToken);
}

/// <summary>
/// What a retrospective reads. Each JSON document is written to the run's Hand-off volume unchanged.
/// <paramref name="TrackRecordJson"/> is <see langword="null"/> while no suggestion has a track record.
/// <paramref name="FrictionJson"/> is <see langword="null"/> when no run in the packet's window reported friction.
/// <paramref name="Source"/> names the Foundry repository whose source the run reads, or why it has none.
/// </summary>
public sealed record RetrospectiveInput(
    Guid AuditId,
    string PacketJson,
    string SuggestionsJson,
    string RepositoriesJson,
    string? TrackRecordJson,
    string? FrictionJson,
    RetrospectiveSource Source);

/// <summary>Where a retrospective's source comes from.</summary>
public abstract record RetrospectiveSource
{
    private RetrospectiveSource()
    {
    }

    /// <summary>The Foundry repository setting names a monitored repository that still exists.</summary>
    public sealed record Repository(Guid MonitoredRepositoryId) : RetrospectiveSource;

    /// <summary>
    /// The run reads the packet only. <paramref name="Reason"/> is one of <see cref="SourceUnavailableReasons"/>.
    /// </summary>
    public sealed record Unavailable(string Reason) : RetrospectiveSource;
}

/// <summary>Why a retrospective ran without Foundry's source, as recorded on its audit.</summary>
public static class SourceUnavailableReasons
{
    public const string RepositoryUnset = "repository_unset";

    public const string RepositoryRemoved = "repository_removed";

    public const string NoRunningCommit = "no_running_commit";

    public const string CommitNotOnRemote = "commit_not_on_remote";
}
