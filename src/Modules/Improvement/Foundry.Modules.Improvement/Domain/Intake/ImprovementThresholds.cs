namespace Foundry.Modules.Improvement.Domain.Intake;

/// <summary>The tunable limits of suggestion intake, kept in one place.</summary>
internal static class ImprovementThresholds
{
    /// <summary>A proposed suggestion below this benefit is dropped.</summary>
    public const int MinimumBenefit = 3;

    /// <summary>The most new suggestions one <c>postmortem</c> verdict may add.</summary>
    public const int MaxNewPerPostmortem = 1;

    /// <summary>The most new suggestions one <c>retrospective</c> verdict may add.</summary>
    public const int MaxNewPerRetrospective = 5;

    /// <summary>An open suggestion no accepted citation names in this many <c>retrospective</c> verdicts in a row goes stale.</summary>
    public const int RetrospectivesUntilStale = 4;

    /// <summary>The most bytes of closed suggestions (as JSON) the <c>retrospective</c> is given; the oldest are dropped first.</summary>
    public const int MaxClosedSuggestionsBytes = 32 * 1024;

    /// <summary>
    /// The most bytes of friction notes (as JSON) the <c>retrospective</c> is given; notes are taken round-robin across
    /// categories, newest first within each, and the first is always kept.
    /// </summary>
    public const int MaxFrictionNotesBytes = 48 * 1024;

    /// <summary>
    /// The most bytes of suggestions (each entry's id, title and summary or reason) a <c>postmortem</c> is given; its facts
    /// keep their own budget.
    /// </summary>
    public const int PostmortemSuggestionsMaxBytes = 16 * 1024;

    /// <summary>A merged suggestion's after-window ends at the latest this long after it started.</summary>
    public static readonly TimeSpan MeasurementWindow = TimeSpan.FromDays(30);

    /// <summary>An after-window ends early once every candidate entry counted this many in its denominator.</summary>
    public const int MeasurementRunTarget = 40;

    /// <summary>An entry whose after-window counted fewer than this in its denominator does not decide the outcome.</summary>
    public const int MeasurementMinimumRuns = 10;
}
