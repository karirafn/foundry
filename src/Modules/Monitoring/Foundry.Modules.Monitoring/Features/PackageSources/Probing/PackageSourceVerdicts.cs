using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Monitoring.Features.PackageSources.Probing;

/// <summary>Reads stored Package Source verdicts; never probes.</summary>
internal interface IPackageSourceVerdicts
{
    /// <summary>
    /// The stored verdict for <paramref name="sourceUrl"/> with the credential Foundry reads it with: the registered
    /// Package Source Credential when there is one, else <paramref name="fallback"/>, and since when that pair's checks
    /// have come back Unreachable. Unchecked when there is none.
    /// </summary>
    Task<PackageSourceReading> ReadAsync(
        Uri sourceUrl,
        ProbeCredential fallback,
        CancellationToken cancellationToken);
}

/// <summary>A stored verdict and, when its checks have since come back Unreachable, since when.</summary>
internal sealed record PackageSourceReading(PackageSourceVerdict Verdict, PackageSourceUnreachable? Unreachable)
{
    /// <summary>
    /// The Unreachable spell that will block dispatch at its <see cref="PackageSourceUnreachable.BlocksAt"/> if it
    /// continues: only a Readable verdict has a grace to lose.
    /// </summary>
    public PackageSourceUnreachable? Grace => Verdict is PackageSourceVerdict.Readable ? Unreachable : null;
}

internal sealed class PackageSourceVerdicts(DbContext dbContext) : IPackageSourceVerdicts
{
    public async Task<PackageSourceReading> ReadAsync(
        Uri sourceUrl,
        ProbeCredential fallback,
        CancellationToken cancellationToken)
    {
        PackageSource? source = await dbContext.Set<PackageSource>()
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.ServiceIndexUrl == sourceUrl, cancellationToken);

        if (source is null)
        {
            return new PackageSourceReading(new PackageSourceVerdict.Unchecked(), Unreachable: null);
        }

        ProbeCredential credential = source.CredentialFor(fallback);
        return new PackageSourceReading(source.VerdictFor(credential), source.UnreachableFor(credential));
    }
}
