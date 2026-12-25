using System.Diagnostics;

namespace Foundry.Modules.Monitoring.Features.ReviewConflict;

/// <summary>What a review conflict check found for its pair: the Publisher's check-only rebase results.</summary>
public enum ReviewConflictOutcome
{
    /// <summary>The pull request rebases onto the default branch without a conflict.</summary>
    Clean,

    /// <summary>The pull request already holds the default branch's head.</summary>
    UpToDate,

    /// <summary>The pull request conflicts with the default branch.</summary>
    Conflict,
}

/// <summary>The wire names of <see cref="ReviewConflictOutcome"/>, as the <c>outcome</c> column stores them.</summary>
internal static class ReviewConflictOutcomeNames
{
    public const string Clean = "clean";
    public const string UpToDate = "up_to_date";
    public const string Conflict = "conflict";

    public static string ToName(ReviewConflictOutcome outcome) =>
        outcome switch
        {
            ReviewConflictOutcome.Clean => Clean,
            ReviewConflictOutcome.UpToDate => UpToDate,
            ReviewConflictOutcome.Conflict => Conflict,
            _ => throw new UnreachableException($"Unhandled review conflict outcome {outcome}."),
        };

    public static ReviewConflictOutcome FromName(string name) =>
        name switch
        {
            Clean => ReviewConflictOutcome.Clean,
            UpToDate => ReviewConflictOutcome.UpToDate,
            Conflict => ReviewConflictOutcome.Conflict,
            _ => throw new InvalidOperationException($"Unknown review conflict outcome '{name}'."),
        };
}
