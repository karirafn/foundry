namespace Foundry.Modules.Monitoring.Contracts.Queries;

/// <summary>The category of provider change a scheduled poll found that no webhook delivery announced (ADR 0085).</summary>
public enum MissedChangeCategory
{
    /// <summary>Issue detection, detail change or untrack in the issue listing.</summary>
    IssueListing,

    /// <summary>A closed issue, a closed pull request or new review feedback.</summary>
    Review,

    /// <summary>A provider-driven checks verdict.</summary>
    Checks,

    /// <summary>A change in the default branch's protection rules.</summary>
    BranchRules,
}
