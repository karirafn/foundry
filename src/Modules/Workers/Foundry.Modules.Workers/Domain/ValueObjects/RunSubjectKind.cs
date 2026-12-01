namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>What a worker run is for. Each <see cref="WorkerRole"/> declares one.</summary>
public enum RunSubjectKind
{
    /// <summary>The run claims its issue and reports its outcome to it.</summary>
    ClaimedIssue,

    /// <summary>The run reads a finished issue without claiming it; the issue keeps its state.</summary>
    FinishedIssue,

    /// <summary>The run belongs to no issue (the retrospective).</summary>
    None,
}

internal static class RunSubjectKindTokens
{
    public const string ClaimedIssue = "claimed_issue";
    public const string FinishedIssue = "finished_issue";
    public const string None = "none";

    public static string ToToken(RunSubjectKind kind) => kind switch
    {
        RunSubjectKind.ClaimedIssue => ClaimedIssue,
        RunSubjectKind.FinishedIssue => FinishedIssue,
        RunSubjectKind.None => None,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static RunSubjectKind FromToken(string token) => token switch
    {
        ClaimedIssue => RunSubjectKind.ClaimedIssue,
        FinishedIssue => RunSubjectKind.FinishedIssue,
        None => RunSubjectKind.None,
        _ => throw new InvalidOperationException($"Unknown stored run subject kind: {token}"),
    };
}
