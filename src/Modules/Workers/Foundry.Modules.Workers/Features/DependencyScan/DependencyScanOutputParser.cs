using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.Modules.Workers.Features.DependencyScan;

/// <summary>
/// Reads <c>scan.sh</c>'s stdout into the scan's facts. Each line may carry the timestamp prefix Docker adds to
/// logs read with timestamps. Each tool prints one status line per commit,
/// <c>FOUNDRY_SCAN_STATUS &lt;tool&gt; &lt;base|head&gt; &lt;scanned|not_applicable|failed&gt; [&lt;reason&gt;]</c>, except that
/// a tool scanned at head with no findings prints no base status, and one line per vulnerability,
/// <c>FOUNDRY_SCAN_FINDING &lt;tool&gt; &lt;base|head&gt;</c> followed by the tab-separated package id, resolved version,
/// severity, advisory URL and project. A line that does not parse, a finding of a commit that did not scan, or a
/// missing or repeated status line fails its tool as malformed output: no line is skipped.
/// </summary>
internal static class DependencyScanOutputParser
{
    private const string LinePrefix = "FOUNDRY_SCAN_";
    private const string StatusPrefix = "FOUNDRY_SCAN_STATUS ";
    private const string FindingPrefix = "FOUNDRY_SCAN_FINDING ";
    private const int FindingFieldCount = 5;

    public static DependencyScanFacts Parse(string? log)
    {
        Dictionary<DependencyScanTool, ToolLines> tools = Enum.GetValues<DependencyScanTool>()
            .ToDictionary(tool => tool, _ => new ToolLines());

        foreach (string rawLine in (log ?? string.Empty).Split('\n'))
        {
            string line = DockerLogLine.StripTimestamp(rawLine.TrimEnd('\r'));

            if (!line.StartsWith(LinePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (line.StartsWith(StatusPrefix, StringComparison.Ordinal))
            {
                ReadStatus(line[StatusPrefix.Length..], tools);
            }
            else if (line.StartsWith(FindingPrefix, StringComparison.Ordinal))
            {
                ReadFinding(line[FindingPrefix.Length..], tools);
            }
            else
            {
                MarkAllMalformed(tools);
            }
        }

        return DependencyScanFacts.Derive([.. tools.Select(entry => entry.Value.ToReport(entry.Key))]);
    }

    private static void ReadStatus(string rest, Dictionary<DependencyScanTool, ToolLines> tools)
    {
        string[] tokens = rest.Split(' ');

        if (tokens.Length < 3 || !TryTool(tokens[0], out DependencyScanTool tool))
        {
            MarkAllMalformed(tools);
            return;
        }

        ToolLines lines = tools[tool];

        if (!TryCommit(tokens[1], out Commit commit) || ParseStatus(tokens[2..]) is not { } status)
        {
            lines.Malformed = true;
            return;
        }

        lines.SetStatus(commit, status);
    }

    private static void ReadFinding(string rest, Dictionary<DependencyScanTool, ToolLines> tools)
    {
        string[] fields = rest.Split('\t');
        string[] header = fields[0].Split(' ');

        if (header.Length != 2 || !TryTool(header[0], out DependencyScanTool tool))
        {
            MarkAllMalformed(tools);
            return;
        }

        ToolLines lines = tools[tool];

        if (!TryCommit(header[1], out Commit commit)
            || fields.Length != FindingFieldCount + 1
            || fields.Skip(1).Any(string.IsNullOrWhiteSpace))
        {
            lines.Malformed = true;
            return;
        }

        lines.Findings(commit).Add(new ScanFinding(
            tool,
            packageId: fields[1],
            resolvedVersion: fields[2],
            ScanSeverityNormalization.Normalize(fields[3]),
            advisoryUrl: fields[4],
            project: fields[5]));
    }

    // timeout is never printed: only Foundry knows the scan ran out of time.
    private static ScanStatus? ParseStatus(string[] tokens) => tokens switch
    {
        ["scanned"] => ScanStatus.Scanned,
        ["not_applicable"] => ScanStatus.NotApplicable,
        ["failed", "restore"] => ScanStatus.Failed(ScanFailureReason.Restore),
        ["failed", "tool_error"] => ScanStatus.Failed(ScanFailureReason.ToolError),
        ["failed", "malformed_output"] => ScanStatus.Failed(ScanFailureReason.MalformedOutput),
        _ => null,
    };

    private static bool TryTool(string token, out DependencyScanTool tool)
    {
        switch (token)
        {
            case "dotnet":
                tool = DependencyScanTool.Dotnet;
                return true;
            case "npm":
                tool = DependencyScanTool.Npm;
                return true;
            default:
                tool = default;
                return false;
        }
    }

    private static bool TryCommit(string token, out Commit commit)
    {
        switch (token)
        {
            case "base":
                commit = Commit.Base;
                return true;
            case "head":
                commit = Commit.Head;
                return true;
            default:
                commit = default;
                return false;
        }
    }

    private static void MarkAllMalformed(Dictionary<DependencyScanTool, ToolLines> tools)
    {
        foreach (ToolLines lines in tools.Values)
        {
            lines.Malformed = true;
        }
    }

    private enum Commit
    {
        Base,
        Head,
    }

    private sealed class ToolLines
    {
        private readonly List<ScanFinding> _baseFindings = [];
        private readonly List<ScanFinding> _headFindings = [];
        private ScanStatus? _baseStatus;
        private ScanStatus? _headStatus;

        public bool Malformed { get; set; }

        public List<ScanFinding> Findings(Commit commit) => commit == Commit.Base ? _baseFindings : _headFindings;

        public void SetStatus(Commit commit, ScanStatus status)
        {
            if ((commit == Commit.Base ? _baseStatus : _headStatus) is not null)
            {
                Malformed = true;
                return;
            }

            if (commit == Commit.Base)
            {
                _baseStatus = status;
            }
            else
            {
                _headStatus = status;
            }
        }

        public ToolScanReport ToReport(DependencyScanTool tool)
        {
            if (!Malformed
                && _baseStatus is null
                && _baseFindings.Count == 0
                && _headStatus is ScanStatus.ScannedStatus
                && _headFindings.Count == 0)
            {
                return ToolScanReport.ScannedClean(tool);
            }

            if (Malformed
                || _baseStatus is null
                || _headStatus is null
                || (_baseFindings.Count > 0 && _baseStatus is not ScanStatus.ScannedStatus)
                || (_headFindings.Count > 0 && _headStatus is not ScanStatus.ScannedStatus))
            {
                return ToolScanReport.Failed(tool, ScanFailureReason.MalformedOutput);
            }

            return ToolScanReport.FromCommits(tool, _baseStatus, _baseFindings, _headStatus, _headFindings);
        }
    }
}
