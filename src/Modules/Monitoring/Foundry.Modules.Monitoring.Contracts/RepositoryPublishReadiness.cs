namespace Foundry.Modules.Monitoring.Contracts;

/// <param name="Host">The repository's provider host (<c>MonitoredRepository.Host</c>), which a host pause holds.</param>
public sealed record RepositoryPublishReadiness(string Host, PublishHold Hold);
