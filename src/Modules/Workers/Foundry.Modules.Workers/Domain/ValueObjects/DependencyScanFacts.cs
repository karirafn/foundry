namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>One tool's <see cref="ScanStatus"/> in a <see cref="DependencyScanFacts"/>.</summary>
public sealed record ToolScanStatus(DependencyScanTool Tool, ScanStatus Status);

/// <summary>
/// The facts of a review's <b>Dependency Scan</b>: each tool's <see cref="ScanStatus"/>, the findings the change
/// introduced, numbered <c>SF1…SFn</c>, and how many findings the merge base already had. Code derives them from the
/// raw findings at both commits, so the reviewer and the post-run checks see the same set.
/// </summary>
public sealed record DependencyScanFacts
{
    /// <summary>The most introduced findings a review is given and may answer; mirrors <c>scanFindings.maxItems</c> in the review verdict schema.</summary>
    public const int MaxReviewedFindings = 200;

    private static readonly StringComparer PackageOrder = StringComparer.OrdinalIgnoreCase;

    public DependencyScanFacts(
        IReadOnlyList<ToolScanStatus> tools,
        IReadOnlyList<IntroducedFinding> introduced,
        int preExistingCount)
    {
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(introduced);
        ArgumentOutOfRangeException.ThrowIfNegative(preExistingCount);

        if (tools.Count == 0 || tools.Select(tool => tool.Tool).Distinct().Count() != tools.Count)
        {
            throw new ArgumentException("A dependency scan names each tool once.", nameof(tools));
        }

        for (int i = 0; i < introduced.Count; i++)
        {
            if (introduced[i].Number != i + 1)
            {
                throw new ArgumentException("Introduced findings are numbered 1…n in order.", nameof(introduced));
            }
        }

        Tools = [.. tools];
        Introduced = [.. introduced];
        PreExistingCount = preExistingCount;
    }

    public IReadOnlyList<ToolScanStatus> Tools { get; }

    public IReadOnlyList<IntroducedFinding> Introduced { get; }

    /// <summary>
    /// The findings the review is given, in ascending SF order: all of them, or when more than
    /// <see cref="MaxReviewedFindings"/> were introduced, the most severe ones (unknown severity last), lowest SF number first.
    /// </summary>
    public IReadOnlyList<IntroducedFinding> SuppliedToReview =>
        Introduced.Count <= MaxReviewedFindings
            ? Introduced
            : [.. Introduced.OrderByDescending(finding => finding.Severity).ThenBy(finding => finding.Number)
                .Take(MaxReviewedFindings).OrderBy(finding => finding.Number)];

    /// <summary>The introduced findings over the cap that the review is not given, in ascending SF order.</summary>
    public IReadOnlyList<IntroducedFinding> NotSuppliedToReview =>
        Introduced.Count <= MaxReviewedFindings
            ? []
            : [.. Introduced.Except(SuppliedToReview).OrderBy(finding => finding.Number)];

    /// <summary>How many distinct findings at the reviewed commit the merge base already had; counted, never numbered.</summary>
    public int PreExistingCount { get; }

    /// <summary>Whether any tool failed, so its absence of findings proves nothing.</summary>
    public bool HasFailedTool => Tools.Any(tool => tool.Status is ScanStatus.FailedStatus);

    /// <summary>The scan of a review that changed no Dependency Manifest: no tool ran.</summary>
    public static DependencyScanFacts Unchanged() =>
        new([.. Enum.GetValues<DependencyScanTool>().Select(tool => new ToolScanStatus(tool, ScanStatus.Unchanged))], [], 0);

    /// <summary>A scan whose every tool failed for <paramref name="reason"/>, such as a scan that did not finish.</summary>
    public static DependencyScanFacts Failed(ScanFailureReason reason) =>
        Derive([.. Enum.GetValues<DependencyScanTool>().Select(tool => ToolScanReport.Failed(tool, reason))]);

    /// <summary>
    /// Derives the facts from each tool's report: a finding at the reviewed commit is introduced when the merge base
    /// had no finding with its key (<see cref="ScanFinding.Key"/>), and pre-existing otherwise. Findings with one key
    /// merge into one, listing every resolved version and project, at the highest severity reported.
    /// </summary>
    public static DependencyScanFacts Derive(IReadOnlyList<ToolScanReport> reports)
    {
        ArgumentNullException.ThrowIfNull(reports);

        List<ScanFinding[]> introducedGroups = [];
        int preExisting = 0;

        foreach (ToolScanReport report in reports)
        {
            HashSet<ScanFinding.FindingKey> baseKeys = [.. report.BaseFindings.Select(finding => finding.Key)];

            foreach (IGrouping<ScanFinding.FindingKey, ScanFinding> group in report.HeadFindings.GroupBy(finding => finding.Key))
            {
                if (baseKeys.Contains(group.Key))
                {
                    preExisting++;
                }
                else
                {
                    introducedGroups.Add([.. group]);
                }
            }
        }

        IntroducedFinding[] introduced =
        [
            .. introducedGroups
                .Select(group => (Group: group, PackageId: group.Select(finding => finding.PackageId).Order(StringComparer.Ordinal).First()))
                .OrderBy(entry => entry.Group[0].Tool)
                .ThenBy(entry => entry.PackageId, PackageOrder)
                .ThenBy(entry => entry.Group[0].AdvisoryUrl, StringComparer.Ordinal)
                .ThenBy(entry => entry.PackageId, StringComparer.Ordinal)
                .Select((entry, index) => new IntroducedFinding(
                    index + 1,
                    entry.Group[0].Tool,
                    entry.PackageId,
                    [.. entry.Group.Select(finding => finding.ResolvedVersion).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                    entry.Group.Max(finding => finding.Severity),
                    entry.Group[0].AdvisoryUrl,
                    [.. entry.Group.Select(finding => finding.Project).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)])),
        ];

        return new DependencyScanFacts(
            [.. reports.Select(report => new ToolScanStatus(report.Tool, report.Status))],
            introduced,
            preExisting);
    }

    public bool Equals(DependencyScanFacts? other) =>
        other is not null
        && Tools.SequenceEqual(other.Tools)
        && Introduced.SequenceEqual(other.Introduced)
        && PreExistingCount == other.PreExistingCount;

    public override int GetHashCode() => HashCode.Combine(Tools.Count, Introduced.Count, PreExistingCount);
}
