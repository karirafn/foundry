namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>
/// An issue's pull request as its latest completed review run with review facts saw it (a carried approval included):
/// every changed path with its class, and the lines the diff adds, each with the class of its path. Commits pushed after
/// that review are not in it, and deleted lines are never recorded.
/// </summary>
public sealed record ReviewedChange(
    Guid IssueId,
    WorkerRunId RunId,
    DateTimeOffset ReviewedAt,
    IReadOnlyList<ReviewedPath> Paths,
    IReadOnlyList<ReviewedLineRange> AddedLines)
{
    /// <summary>The summed length of the added ranges whose path is of <paramref name="pathClass"/>.</summary>
    public int AddedLineCount(ReviewedPathClass pathClass) =>
        AddedLines.Where(range => range.Class == pathClass).Sum(range => range.LineCount);
}

/// <summary>One path the reviewed diff changed, as git printed it, with how it changed and its class.</summary>
public sealed record ReviewedPath(string Path, ReviewedPathStatus Status, ReviewedPathClass Class);

/// <summary>
/// The lines one hunk adds to <paramref name="Path"/>, from <paramref name="Start"/> to <paramref name="End"/> inclusive,
/// with the class of that path.
/// </summary>
public sealed record ReviewedLineRange(string Path, int Start, int End, ReviewedPathClass Class)
{
    public int LineCount => End - Start + 1;
}

public enum ReviewedPathStatus
{
    Added,
    Modified,
    Deleted,
}

/// <summary>What a changed path is to a review (ADR 0114).</summary>
public enum ReviewedPathClass
{
    /// <summary>Code that ships: any path that is neither a test nor documentation or an image.</summary>
    Production,

    /// <summary>A test file, or a file in a test directory or test project.</summary>
    Test,

    /// <summary>Documentation or an image.</summary>
    Other,
}
