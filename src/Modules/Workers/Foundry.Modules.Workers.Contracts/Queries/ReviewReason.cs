namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>One thing that made a review request changes, in the reviewer's own words.</summary>
public abstract record ReviewReason
{
    private ReviewReason()
    {
    }

    /// <summary>A blocking finding.</summary>
    public sealed record Finding(ReviewCategory Category, string Path, string Body) : ReviewReason;

    /// <summary>An acceptance criterion judged unmet, by its id (<c>AC1</c>…).</summary>
    public sealed record UnmetCriterion(string Id, string Evidence) : ReviewReason;

    /// <summary>The change's tests were judged missing.</summary>
    public sealed record MissingTests(string Reason) : ReviewReason;

    /// <summary>A blocking answer for an introduced dependency finding, by its id (<c>SF1</c>…).</summary>
    public sealed record ScanFinding(string Id, string Evidence) : ReviewReason;
}
