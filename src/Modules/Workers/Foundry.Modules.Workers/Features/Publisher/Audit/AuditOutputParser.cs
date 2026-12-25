using System.Globalization;
using System.Text.RegularExpressions;

using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.Modules.Workers.Features.Publisher.Audit;

/// <summary>
/// Reads an audit-mode Publisher run's exit: a final <c>FOUNDRY_AUDIT_READY</c> line on success. Before it, when a
/// source was asked for, one <c>FOUNDRY_SOURCE_PATH</c> line per file and <c>FOUNDRY_SOURCE_READY</c>, or
/// <c>FOUNDRY_SOURCE_UNAVAILABLE commit_not_on_remote</c> when the commit is not on the remote; then, when a target was
/// asked for, one <c>FOUNDRY_TARGET_PATH</c> line per file and <c>FOUNDRY_TARGET_READY</c>, or
/// <c>FOUNDRY_TARGET_UNAVAILABLE &lt;reason&gt;</c>. A failure is read as Prepare's is.
/// </summary>
internal static partial class AuditOutputParser
{
    public const string MissingReadyMessage = "The Publisher finished without reporting the audit input ready.";

    private const string TargetPrefix = "TARGET_";

    public static AuditPrepareOutcome Parse(long exitCode, string? log, CommitSha? requestedCommit, bool targetRequested)
    {
        string text = log ?? string.Empty;

        if (exitCode != 0)
        {
            string suffix = PublisherLogTail.LastLine(text) is { } line ? $": {line}" : ".";

            return ContainerOutputParser.FindBootstrapSentinel(text) is { } sentinel
                ? new AuditPrepareOutcome.Failed(PrepareOutputParser.BootstrapFailure(SecretRedactor.Redact(sentinel)))
                : new AuditPrepareOutcome.Failed(new FailureReason.ContainerError(string.Create(
                    CultureInfo.InvariantCulture,
                    $"The Publisher exited with code {exitCode} before preparing the audit input{suffix}")));
        }

        List<string> lines = [.. LinePattern().Matches(text).Select(match => match.Groups["body"].Value)];

        if (lines.Count == 0 || lines[^1] != "AUDIT_READY")
        {
            return MissingReady();
        }

        // The target block follows the source block, so the first TARGET_ line splits the two.
        List<string> body = lines[..^1];
        int targetStart = body.FindIndex(line => line.StartsWith(TargetPrefix, StringComparison.Ordinal));
        List<string> sourceLines = targetStart < 0 ? body : body[..targetStart];
        List<string> targetLines = targetStart < 0 ? [] : body[targetStart..];

        AuditTarget? target = null;
        if (targetRequested)
        {
            if (ParseTarget(targetLines) is not { } parsedTarget)
            {
                return MissingReady();
            }

            target = parsedTarget;
        }
        else if (targetLines.Count > 0)
        {
            return MissingReady();
        }

        if (requestedCommit is not { } commit)
        {
            return sourceLines.Count == 0
                ? new AuditPrepareOutcome.Prepared(Source: null, CommitNotOnRemote: false, target)
                : MissingReady();
        }

        if (sourceLines is ["SOURCE_UNAVAILABLE commit_not_on_remote"])
        {
            return new AuditPrepareOutcome.Prepared(Source: null, CommitNotOnRemote: true, target);
        }

        return ReadyPaths(sourceLines, "SOURCE_PATH ", "SOURCE_READY") is { } paths
            ? new AuditPrepareOutcome.Prepared(RetrospectiveSourceFacts.From(commit, paths), CommitNotOnRemote: false, target)
            : MissingReady();
    }

    private static AuditTarget? ParseTarget(List<string> lines)
    {
        const string unavailablePrefix = "TARGET_UNAVAILABLE ";
        if (lines is [{ } only] && only.StartsWith(unavailablePrefix, StringComparison.Ordinal)
            && only.Length > unavailablePrefix.Length)
        {
            return new AuditTarget.Unavailable(only[unavailablePrefix.Length..]);
        }

        return ReadyPaths(lines, "TARGET_PATH ", "TARGET_READY") is { } paths ? new AuditTarget.Bundled(paths) : null;
    }

    // A block of "<pathPrefix><path>" lines closed by <readyLine>; null when any line is out of place or a path is empty.
    private static List<string>? ReadyPaths(List<string> lines, string pathPrefix, string readyLine)
    {
        if (lines.Count == 0 || lines[^1] != readyLine)
        {
            return null;
        }

        List<string> paths = [];
        foreach (string line in lines[..^1])
        {
            if (!line.StartsWith(pathPrefix, StringComparison.Ordinal) || line.Length == pathPrefix.Length)
            {
                return null;
            }

            paths.Add(line[pathPrefix.Length..]);
        }

        return paths;
    }

    private static AuditPrepareOutcome.Failed MissingReady() =>
        new(new FailureReason.ContainerError(MissingReadyMessage));

    // Anchored to the start of a line (after the optional Docker timestamp), like Prepare's lines.
    [GeneratedRegex(
        @"^(?:\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2}) )?FOUNDRY_(?<body>(?:AUDIT_READY|(?:SOURCE|TARGET)_[A-Z]+(?: [^\r\n]*)?))\r?$",
        RegexOptions.ExplicitCapture | RegexOptions.Multiline,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex LinePattern();
}
