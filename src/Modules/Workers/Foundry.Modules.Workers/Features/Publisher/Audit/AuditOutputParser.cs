using System.Globalization;
using System.Text.RegularExpressions;

using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.Modules.Workers.Features.Publisher.Audit;

/// <summary>
/// Reads an audit-mode Publisher run's exit: a final <c>FOUNDRY_AUDIT_READY</c> line on success, preceded by one
/// <c>FOUNDRY_SOURCE_PATH</c> line per file and <c>FOUNDRY_SOURCE_READY</c> when the source was bundled, or
/// <c>FOUNDRY_SOURCE_UNAVAILABLE commit_not_on_remote</c> when the commit is not on the remote. A failure is read as
/// Prepare's is.
/// </summary>
internal static partial class AuditOutputParser
{
    public const string MissingReadyMessage = "The Publisher finished without reporting the audit input ready.";

    public static AuditPrepareOutcome Parse(long exitCode, string? log, CommitSha? requestedCommit)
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
            return new AuditPrepareOutcome.Failed(new FailureReason.ContainerError(MissingReadyMessage));
        }

        if (requestedCommit is not { } commit)
        {
            return lines.Count == 1
                ? new AuditPrepareOutcome.Prepared(Source: null, CommitNotOnRemote: false)
                : new AuditPrepareOutcome.Failed(new FailureReason.ContainerError(MissingReadyMessage));
        }

        if (lines is ["SOURCE_UNAVAILABLE commit_not_on_remote", "AUDIT_READY"])
        {
            return new AuditPrepareOutcome.Prepared(Source: null, CommitNotOnRemote: true);
        }

        if (lines.Count < 2 || lines[^2] != "SOURCE_READY")
        {
            return new AuditPrepareOutcome.Failed(new FailureReason.ContainerError(MissingReadyMessage));
        }

        const string pathPrefix = "SOURCE_PATH ";
        List<string> paths = [];
        foreach (string line in lines[..^2])
        {
            if (!line.StartsWith(pathPrefix, StringComparison.Ordinal) || line.Length == pathPrefix.Length)
            {
                return new AuditPrepareOutcome.Failed(new FailureReason.ContainerError(MissingReadyMessage));
            }

            paths.Add(line[pathPrefix.Length..]);
        }

        return new AuditPrepareOutcome.Prepared(RetrospectiveSourceFacts.From(commit, paths), CommitNotOnRemote: false);
    }

    // Anchored to the start of a line (after the optional Docker timestamp), like Prepare's lines.
    [GeneratedRegex(
        @"^(?:\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2}) )?FOUNDRY_(?<body>(?:AUDIT_READY|SOURCE_[A-Z]+(?: [^\r\n]*)?))\r?$",
        RegexOptions.ExplicitCapture | RegexOptions.Multiline,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex LinePattern();
}
