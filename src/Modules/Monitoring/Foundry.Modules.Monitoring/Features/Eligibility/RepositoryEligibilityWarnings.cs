using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.PackageSources;
using Foundry.Modules.Monitoring.Features.PackageSources.Probing;

namespace Foundry.Modules.Monitoring.Features.Eligibility;

/// <summary>
/// What will make a repository Ineligible if it continues, read from stored verdicts when the repository is listed:
/// each declared Package Source that Foundry reads but whose checks have since come back Unreachable. Never stored;
/// the repository's eligibility is unchanged by it.
/// </summary>
internal sealed class RepositoryEligibilityWarnings(IPackageSourceVerdicts packageSourceVerdicts)
{
    /// <summary>The warnings for <paramref name="repository"/>, read with <paramref name="account"/> as fallback.</summary>
    public async Task<IReadOnlyList<EligibilityWarningInfo>> ForAsync(
        MonitoredRepository repository,
        Credential account,
        CancellationToken cancellationToken)
    {
        List<EligibilityWarningInfo> warnings = [];
        foreach (DeclaredPackageSource source in repository.DeclaredPackageSources)
        {
            ProbeCredential fallback = PackageSourceAccess.FallbackFor(source.ServiceIndexUrl, repository.Host, account);
            PackageSourceReading reading = await packageSourceVerdicts.ReadAsync(
                source.ServiceIndexUrl,
                fallback,
                cancellationToken);

            if (reading.Grace is not { } grace)
            {
                continue;
            }

            string url = source.ServiceIndexUrl.AbsoluteUri;
            string rule = EligibilityWarningInfo.PackageSourceUnreachableGraceRule(url);
            if (warnings.Any(w => w.Rule == rule))
            {
                continue;
            }

            warnings.Add(new EligibilityWarningInfo(
                rule,
                EligibilityWarningInfo.PackageSourceUnreachableGraceDescription(url, grace.Since, grace.Reason, grace.BlocksAt)));
        }

        return warnings;
    }
}
