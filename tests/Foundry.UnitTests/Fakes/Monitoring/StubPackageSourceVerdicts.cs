using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.PackageSources;
using Foundry.Modules.Monitoring.Features.PackageSources.Probing;

namespace Foundry.UnitTests.Fakes.Monitoring;

/// <summary>Stored verdicts keyed by source URL and probe credential; anything not stored is Unchecked.</summary>
internal sealed class StubPackageSourceVerdicts : IPackageSourceVerdicts
{
    private readonly Dictionary<(string Url, ProbeCredential Credential), PackageSourceReading> _readings = [];

    public List<(Uri Url, ProbeCredential Credential)> Reads { get; } = [];

    public StubPackageSourceVerdicts With(
        string url,
        ProbeCredential credential,
        PackageSourceVerdict verdict,
        PackageSourceUnreachable? unreachable = null)
    {
        _readings[(new Uri(url).AbsoluteUri, credential)] = new PackageSourceReading(verdict, unreachable);
        return this;
    }

    public Task<PackageSourceReading> ReadAsync(
        Uri sourceUrl,
        ProbeCredential credential,
        CancellationToken cancellationToken)
    {
        Reads.Add((sourceUrl, credential));
        PackageSourceReading reading = _readings.TryGetValue((sourceUrl.AbsoluteUri, credential), out PackageSourceReading? stored)
            ? stored
            : new PackageSourceReading(new PackageSourceVerdict.Unchecked(), Unreachable: null);
        return Task.FromResult(reading);
    }
}
