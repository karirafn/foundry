namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// What one Dependency Scan tool reported for a review: its combined <see cref="ScanStatus"/> and its raw findings at
/// the merge base and at the reviewed commit. Only a scanned tool carries findings.
/// </summary>
public sealed record ToolScanReport
{
    private ToolScanReport(
        DependencyScanTool tool,
        ScanStatus status,
        IReadOnlyList<ScanFinding> baseFindings,
        IReadOnlyList<ScanFinding> headFindings)
    {
        Tool = tool;
        Status = status;
        BaseFindings = baseFindings;
        HeadFindings = headFindings;
    }

    public DependencyScanTool Tool { get; }

    public ScanStatus Status { get; }

    public IReadOnlyList<ScanFinding> BaseFindings { get; }

    public IReadOnlyList<ScanFinding> HeadFindings { get; }

    public static ToolScanReport Failed(DependencyScanTool tool, ScanFailureReason reason) =>
        new(tool, ScanStatus.Failed(reason), [], []);

    /// <summary>
    /// A tool scanned at the reviewed commit with no findings, whose merge base was therefore not scanned: base
    /// findings only mark head findings as pre-existing.
    /// </summary>
    public static ToolScanReport ScannedClean(DependencyScanTool tool) =>
        new(tool, ScanStatus.Scanned, [], []);

    /// <summary>
    /// Combines the tool's status at the merge base and at the reviewed commit: a failure at either fails the tool
    /// (the base's reason first); nothing to scan at both is not applicable; otherwise it scanned, and a commit with
    /// nothing to scan contributes no findings.
    /// </summary>
    public static ToolScanReport FromCommits(
        DependencyScanTool tool,
        ScanStatus baseStatus,
        IReadOnlyList<ScanFinding> baseFindings,
        ScanStatus headStatus,
        IReadOnlyList<ScanFinding> headFindings)
    {
        ArgumentNullException.ThrowIfNull(baseStatus);
        ArgumentNullException.ThrowIfNull(headStatus);
        ArgumentNullException.ThrowIfNull(baseFindings);
        ArgumentNullException.ThrowIfNull(headFindings);

        if (baseStatus is ScanStatus.UnchangedStatus || headStatus is ScanStatus.UnchangedStatus)
        {
            throw new ArgumentException("A commit is scanned, not applicable or failed; only a tool is unchanged.");
        }

        if (baseStatus is ScanStatus.FailedStatus baseFailure)
        {
            return Failed(tool, baseFailure.Reason);
        }

        if (headStatus is ScanStatus.FailedStatus headFailure)
        {
            return Failed(tool, headFailure.Reason);
        }

        if (baseStatus is ScanStatus.NotApplicableStatus && headStatus is ScanStatus.NotApplicableStatus)
        {
            return new ToolScanReport(tool, ScanStatus.NotApplicable, [], []);
        }

        return new ToolScanReport(
            tool,
            ScanStatus.Scanned,
            baseStatus is ScanStatus.ScannedStatus ? [.. baseFindings] : [],
            headStatus is ScanStatus.ScannedStatus ? [.. headFindings] : []);
    }
}
