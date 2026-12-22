using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.CredentialResolution;

namespace Foundry.UnitTests.Fakes.Monitoring;

/// <summary>Resolves every repository to one fixed account, or to none.</summary>
internal sealed class FixedCredentialResolver(Credential? credential) : ICredentialResolver
{
    public int Resolutions { get; private set; }

    public Task<Credential?> ResolveAsync(string host, RepositorySlug slug, CancellationToken cancellationToken)
    {
        Resolutions++;
        return Task.FromResult(credential);
    }
}
