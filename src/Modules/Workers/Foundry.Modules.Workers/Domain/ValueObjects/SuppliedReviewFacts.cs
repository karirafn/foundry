using Foundry.Shared;

namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// The facts code computed for a review run at dispatch (ADR 0114): the pull request and commit under review, the
/// diff's patch-id, every changed path with its class, the lines each hunk adds, the issue's acceptance criteria,
/// whether the checks gate passed, and the Dependency Scan. The run records them, its prompt shows them, and its
/// verdict is checked against them after the run.
/// </summary>
public sealed record SuppliedReviewFacts
{
    public SuppliedReviewFacts(
        PullRequestUrl pullRequestUrl,
        CommitSha reviewedCommit,
        PatchId? patchId,
        IReadOnlyList<ClassifiedPath> classifiedPaths,
        IReadOnlyList<AcceptanceCriterion> criteria,
        IReadOnlyList<AddedLineRange>? addedLines = null,
        bool checksPassed = false,
        DependencyScanFacts? dependencyScan = null,
        PipelineFacts? pipeline = null)
    {
        ArgumentNullException.ThrowIfNull(classifiedPaths);
        ArgumentNullException.ThrowIfNull(criteria);
        ArgumentException.ThrowIfNullOrEmpty(pullRequestUrl.Value, nameof(pullRequestUrl));
        ArgumentException.ThrowIfNullOrEmpty(reviewedCommit.Value, nameof(reviewedCommit));

        if (patchId is not null && classifiedPaths.Count == 0)
        {
            throw new ArgumentException("A patch-id comes from a diff that changed at least one path.", nameof(patchId));
        }

        for (int i = 0; i < criteria.Count; i++)
        {
            if (criteria[i].Number != i + 1)
            {
                throw new ArgumentException("Acceptance criteria are numbered 1…n in order.", nameof(criteria));
            }
        }

        PullRequestUrl = pullRequestUrl;
        ReviewedCommit = reviewedCommit;
        PatchId = patchId;
        ClassifiedPaths = [.. classifiedPaths];
        Criteria = [.. criteria];
        AddedLines = [.. addedLines ?? []];
        ChecksPassed = checksPassed;
        DependencyScan = dependencyScan;
        Pipeline = pipeline;
    }

    /// <summary>
    /// Computes the facts of a review of <paramref name="reviewedCommit"/> from the Publisher's
    /// <paramref name="packet"/>, the issue's <paramref name="issueBody"/>, and whether the checks gate recorded
    /// <c>Passed</c> on that commit (<paramref name="checksPassed"/>).
    /// </summary>
    public static SuppliedReviewFacts Compute(
        PullRequestUrl pullRequestUrl,
        CommitSha reviewedCommit,
        ReviewPacketFacts packet,
        string? issueBody,
        bool checksPassed)
    {
        ArgumentNullException.ThrowIfNull(packet);

        return new SuppliedReviewFacts(
            pullRequestUrl,
            reviewedCommit,
            packet.PatchId,
            [.. packet.ChangedPaths.Select(ClassifiedPath.Of)],
            AcceptanceCriteria.Extract(issueBody),
            packet.AddedLines,
            checksPassed);
    }

    public PullRequestUrl PullRequestUrl { get; }

    public CommitSha ReviewedCommit { get; }

    /// <summary>The reviewed diff's patch-id; <see langword="null"/> for a diff with no changes.</summary>
    public PatchId? PatchId { get; }

    public IReadOnlyList<ClassifiedPath> ClassifiedPaths { get; }

    public IReadOnlyList<AcceptanceCriterion> Criteria { get; }

    /// <summary>The lines the reviewed diff adds; empty for facts recorded before the Publisher reported them.</summary>
    public IReadOnlyList<AddedLineRange> AddedLines { get; }

    /// <summary>
    /// Whether the checks gate recorded <c>Passed</c> on the reviewed commit (ADR 0119), so a criterion may be answered
    /// <c>covered_by_checks</c>. <see langword="false"/> for facts recorded before the checks result was supplied.
    /// </summary>
    public bool ChecksPassed { get; }

    /// <summary>
    /// The review's Dependency Scan; <see langword="null"/> for a carried approval, which scans nothing, and for facts
    /// recorded before the scan step existed.
    /// </summary>
    public DependencyScanFacts? DependencyScan { get; }

    /// <summary>
    /// The reviewed commit's CI pipeline read at dispatch (ADR 0143), against which a criterion answered from a quoted job
    /// log line is checked; <see langword="null"/> when checks did not pass, for a carried approval, and for facts
    /// recorded before pipelines were supplied.
    /// </summary>
    public PipelineFacts? Pipeline { get; }

    /// <summary>These facts with the Dependency Scan the scan step derived.</summary>
    public SuppliedReviewFacts WithDependencyScan(DependencyScanFacts dependencyScan)
    {
        ArgumentNullException.ThrowIfNull(dependencyScan);

        return new SuppliedReviewFacts(
            PullRequestUrl,
            ReviewedCommit,
            PatchId,
            ClassifiedPaths,
            Criteria,
            AddedLines,
            ChecksPassed,
            dependencyScan,
            Pipeline);
    }

    /// <summary>These facts with the reviewed commit's CI pipeline read at dispatch.</summary>
    public SuppliedReviewFacts WithPipeline(PipelineFacts pipeline)
    {
        ArgumentNullException.ThrowIfNull(pipeline);

        return new SuppliedReviewFacts(
            PullRequestUrl,
            ReviewedCommit,
            PatchId,
            ClassifiedPaths,
            Criteria,
            AddedLines,
            ChecksPassed,
            DependencyScan,
            pipeline);
    }

    /// <summary>
    /// These facts with every job log excerpt of a read pipeline replaced by <see cref="PipelineJobLog.Discarded"/>,
    /// for a run that has ended: its verdict was checked against the excerpts before it ended, and nothing reads them after.
    /// </summary>
    public SuppliedReviewFacts WithoutExcerpts() =>
        Pipeline is PipelineFacts.Read read ? WithPipeline(read.WithoutExcerpts()) : this;

    /// <summary>Whether the reviewed diff adds <paramref name="line"/> of <paramref name="path"/>, so a comment can sit on it.</summary>
    public bool IsAddedLine(string path, int line) => AddedLines.Any(range => range.Contains(path, line));

    /// <summary>
    /// Whether the change adds or modifies production code while adding or modifying no test. A deleted test is not a
    /// test change. Computed over every path, however many the prompt shows.
    /// </summary>
    public bool ProductionChangedWithoutTests =>
        ClassifiedPaths.Any(path => path.Class == ChangedFileClass.Production && path.IsAddedOrModified)
        && !ClassifiedPaths.Any(path => path.Class == ChangedFileClass.Test && path.IsAddedOrModified);

    public bool Equals(SuppliedReviewFacts? other) =>
        other is not null
        && PullRequestUrl == other.PullRequestUrl
        && ReviewedCommit == other.ReviewedCommit
        && PatchId == other.PatchId
        && ClassifiedPaths.SequenceEqual(other.ClassifiedPaths)
        && Criteria.SequenceEqual(other.Criteria)
        && AddedLines.SequenceEqual(other.AddedLines)
        && ChecksPassed == other.ChecksPassed
        && Equals(DependencyScan, other.DependencyScan)
        && Equals(Pipeline, other.Pipeline);

    public override int GetHashCode() =>
        HashCode.Combine(PullRequestUrl, ReviewedCommit, PatchId, ClassifiedPaths.Count, Criteria.Count, ChecksPassed);
}
