namespace Foundry.Modules.Settings.Contracts;

/// <summary>
/// The Foundry repository setting: which monitored repository holds Foundry's own source. Each state is named, so an
/// unset setting is never confused with one whose repository has since been removed.
/// </summary>
public abstract record FoundryRepositorySetting
{
    private FoundryRepositorySetting() { }

    /// <summary>No Foundry repository is chosen.</summary>
    public sealed record Unset : FoundryRepositorySetting;

    /// <summary>The chosen repository is still monitored.</summary>
    public sealed record Monitored(Guid RepositoryId) : FoundryRepositorySetting;

    /// <summary>A repository was chosen, but it is no longer monitored; <see cref="RepositoryId"/> is the stale id.</summary>
    public sealed record RepositoryRemoved(Guid RepositoryId) : FoundryRepositorySetting
    {
        /// <summary>The stable reason code for this state.</summary>
        public const string Reason = "repository_removed";
    }
}
