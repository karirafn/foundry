namespace Foundry.Modules.Monitoring.Features.ReviewConflict;

/// <summary>
/// What one review conflict check judges: a pull request's head against the default branch's head. The check's
/// <c>CheckKey</c> is the pair as <c>&lt;pull request head&gt;:&lt;default head&gt;</c>, so a completion is matched to
/// the pair it was asked for.
/// </summary>
internal sealed record ReviewConflictPair
{
    private const char Separator = ':';

    private ReviewConflictPair(string pullRequestHeadSha, string defaultHeadSha)
    {
        PullRequestHeadSha = pullRequestHeadSha;
        DefaultHeadSha = defaultHeadSha;
    }

    public string PullRequestHeadSha { get; }

    public string DefaultHeadSha { get; }

    public string CheckKey => $"{PullRequestHeadSha}{Separator}{DefaultHeadSha}";

    /// <exception cref="ArgumentException">A head is blank or holds the key separator.</exception>
    public static ReviewConflictPair Of(string pullRequestHeadSha, string defaultHeadSha) =>
        new(Validated(pullRequestHeadSha, nameof(pullRequestHeadSha)), Validated(defaultHeadSha, nameof(defaultHeadSha)));

    /// <summary>The pair a <c>CheckKey</c> names, or <see langword="null"/> when it is not one this check built.</summary>
    public static ReviewConflictPair? FromCheckKey(string checkKey)
    {
        string[] heads = checkKey.Split(Separator);
        return heads.Length == 2 && IsHead(heads[0]) && IsHead(heads[1]) ? new ReviewConflictPair(heads[0], heads[1]) : null;
    }

    private static bool IsHead(string sha) => !string.IsNullOrWhiteSpace(sha) && !sha.Contains(Separator, StringComparison.Ordinal);

    private static string Validated(string sha, string parameterName) =>
        IsHead(sha) ? sha : throw new ArgumentException($"A head SHA must be non-blank and hold no '{Separator}'.", parameterName);
}
