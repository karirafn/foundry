using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// The provider issue was closed. <paramref name="PullRequestMerged"/> is true only when the issue holds a pull request
/// the provider reports merged; a person's merge closes the issue too, so this is how a merge is told from a closure.
/// </summary>
public sealed record ProviderIssueClosed(
    MonitoredRepositoryId RepositoryId,
    int IssueNumber,
    bool PullRequestMerged) : IIntegrationEvent;
