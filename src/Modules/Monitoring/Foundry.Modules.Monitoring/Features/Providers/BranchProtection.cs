using Foundry.Modules.Monitoring.Domain.ValueObjects;

namespace Foundry.Modules.Monitoring.Features.Providers;

internal sealed record BranchProtection(
    string DefaultBranch,
    bool RejectDirectPushes,
    bool RejectForcePushes,
    bool RejectDeletion)
{
    /// <summary>
    /// The repository's plan offers no branch rules (a private GitHub repository on GitHub Free), so there are none
    /// to require: such a repository is accepted without them.
    /// </summary>
    public static BranchProtection UnavailableOnPlan(string defaultBranch) =>
        new(defaultBranch, RejectDirectPushes: false, RejectForcePushes: false, RejectDeletion: false)
        {
            IsUnavailableOnPlan = true,
        };

    public bool IsUnavailableOnPlan { get; private init; }

    /// <summary>
    /// The default-branch rules eligibility requires that this protection does not enforce.
    /// Empty when the branch satisfies every rule, or when the plan offers no rules. This is the single definition of the
    /// branch-protection violation set; eligibility composition and branch-rule enforcement
    /// both read it from here.
    /// </summary>
    public IReadOnlyList<EligibilityViolation> Violations
    {
        get
        {
            if (IsUnavailableOnPlan)
            {
                return [];
            }

            List<EligibilityViolation> violations = [];

            if (!RejectDirectPushes)
            {
                violations.Add(EligibilityViolation.AllowDirectPushes());
            }

            if (!RejectForcePushes)
            {
                violations.Add(EligibilityViolation.AllowForcePushes());
            }

            if (!RejectDeletion)
            {
                violations.Add(EligibilityViolation.AllowDeletion());
            }

            return violations;
        }
    }
}
