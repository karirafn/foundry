using System.Diagnostics;

using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Features.Eligibility;

/// <summary>
/// Composes repository eligibility from a persisted write-probe verdict and a branch-rules GET result.
/// </summary>
/// <remarks>
/// Composition rule:
/// - No credential  → Ineligible([NoCredential])            (handled by caller before reaching here)
/// - Verdict Denied → Ineligible([CannotPush])
/// - Verdict Unknown → Unreachable  (never treat unprobed as eligible — pit-of-success)
/// - Verdict Granted → evaluate branch rules → Eligible / Ineligible(violations) / Unreachable;
///   a plan that offers no branch rules → Eligible with BranchRulesUnavailableOnPlan
/// </remarks>
internal sealed class EligibilityComposer(IIssueProviderFactory providerFactory)
{
    public async Task<ComposedEligibility> ComposeAsync(
        RepositorySlug slug,
        WriteProbeVerdict verdict,
        Credential credential,
        string token,
        CancellationToken cancellationToken)
    {
        return verdict switch
        {
            WriteProbeVerdict.Denied => new ComposedEligibility(
                new RepositoryEligibility.Ineligible([EligibilityViolation.CannotPush(slug)]),
                BranchRulesRead: null),
            WriteProbeVerdict.Unknown unknown => new ComposedEligibility(
                FromUnknownReason(unknown.Reason),
                BranchRulesRead: null),
            WriteProbeVerdict.Granted => await EvaluateBranchRulesAsync(
                slug,
                credential,
                token,
                cancellationToken),
            _ => throw new UnreachableException($"Unhandled WriteProbeVerdict variant: {verdict.GetType().Name}"),
        };
    }

    // One arm per reason, so a reason added later fails loudly instead of showing as NeverProbed.
    private static RepositoryEligibility.Unreachable FromUnknownReason(UnknownReason reason) =>
        reason switch
        {
            UnknownReason.Transport => new RepositoryEligibility.Unreachable(UnreachableReason.NeverProbed),
            UnknownReason.RateLimited => new RepositoryEligibility.Unreachable(UnreachableReason.RateLimited),
            UnknownReason.AccessRefused => new RepositoryEligibility.Unreachable(UnreachableReason.AccessRefused),
            _ => throw new UnreachableException($"Unhandled UnknownReason: {reason}"),
        };

    private async Task<ComposedEligibility> EvaluateBranchRulesAsync(
        RepositorySlug slug,
        Credential credential,
        string token,
        CancellationToken cancellationToken)
    {
        IIssueProvider provider = providerFactory.CreateProvider(credential, token);
        Result<BranchProtection> result = await provider.GetBranchProtectionAsync(slug, cancellationToken);
        return new ComposedEligibility(
            EvaluateFromBranchProtection(result),
            result is Result<BranchProtection>.Success read ? read.Value : null);
    }

    internal static RepositoryEligibility EvaluateFromBranchProtection(Result<BranchProtection> result)
    {
        if (result is not Result<BranchProtection>.Success success)
        {
            return new RepositoryEligibility.Unreachable(UnreachableReason.BranchRulesUnavailable);
        }

        if (success.Value.IsUnavailableOnPlan)
        {
            return new RepositoryEligibility.Eligible(branchRulesUnavailableOnPlan: true);
        }

        IReadOnlyList<EligibilityViolation> violations = success.Value.Violations;

        if (violations.Count > 0)
        {
            return new RepositoryEligibility.Ineligible(violations);
        }

        return new RepositoryEligibility.Eligible();
    }
}

/// <param name="Eligibility">The composed eligibility.</param>
/// <param name="BranchRulesRead">
/// The branch rules as read when the read succeeded; <see langword="null"/> when no read ran or it failed.
/// </param>
internal sealed record ComposedEligibility(RepositoryEligibility Eligibility, BranchProtection? BranchRulesRead);
