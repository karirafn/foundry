using System.Globalization;
using System.Text.RegularExpressions;

using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.Modules.Workers.Features.Publisher.Restore;

/// <summary>
/// Reads a restore run's exit: its single <c>FOUNDRY_RESTORE</c> result line and, for a refusal, the
/// <c>FOUNDRY_RESTORE_REFUSED</c> lines before it. Anything else the Publisher printed is diagnostics; output with no
/// readable result is a failure.
/// </summary>
internal static partial class RestoreOutputParser
{
    public const string MissingResultMessage = "The Publisher finished without reporting a restore result.";

    private const int MaxDetailLength = 500;

    public static RestoreOutcome Parse(long exitCode, string? log)
    {
        string output = log ?? string.Empty;
        MatchCollection lines = ResultLinePattern().Matches(output);

        if (lines.Count != 1 || Read(lines[0], output) is not { } outcome)
        {
            string? lastLine = exitCode == 0 ? null : PublisherLogTail.LastLine(log);
            return new RestoreOutcome.Failed(
                exitCode == 0
                    ? MissingResultMessage
                    : string.Create(CultureInfo.InvariantCulture, $"The Publisher exited with code {exitCode} without a restore result{(lastLine is null ? "." : $": {lastLine}")}"));
        }

        return outcome;
    }

    private static RestoreOutcome? Read(Match line, string output)
    {
        string result = line.Groups["result"].Value;
        string rest = line.Groups["rest"].Value;

        return result switch
        {
            "pushed" => ReadPushed(rest),
            "refused" when rest.Length == 0 => ReadRefused(output),
            "failed" => ReadFailed(rest),
            _ => null,
        };
    }

    private static RestoreOutcome.Pushed? ReadPushed(string rest)
    {
        Match pushed = PushedPattern().Match(rest);
        return pushed.Success
            && CommitSha.TryFrom(pushed.Groups["head"].Value, out CommitSha head)
            && int.TryParse(pushed.Groups["files"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int files)
            && files > 0
                ? new RestoreOutcome.Pushed(head, files)
                : null;
    }

    // A refusal with no readable reason line is malformed: the Publisher prints one per failing check.
    private static RestoreOutcome.Refused? ReadRefused(string output)
    {
        List<RevertedFileRestoreRefusal> reasons = [];

        foreach (Match refusal in RefusalLinePattern().Matches(output))
        {
            string path = refusal.Groups["path"].Value;
            RevertedFileRestoreRefusal? read = refusal.Groups["reason"].Value switch
            {
                "stale_head" when !refusal.Groups["path"].Success =>
                    new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.StaleHead, null),
                "blob_unreachable" when path.Length > 0 =>
                    new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.BlobUnreachable, path),
                "path_changed" when path.Length > 0 =>
                    new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.PathChanged, path),
                _ => null,
            };

            if (read is null)
            {
                return null;
            }

            reasons.Add(read);
        }

        return reasons.Count > 0 ? new RestoreOutcome.Refused(reasons) : null;
    }

    private static RestoreOutcome.Failed? ReadFailed(string rest)
    {
        Match failed = FailedPattern().Match(rest);
        if (!failed.Success)
        {
            return null;
        }

        string detail = SecretRedactor.Redact(failed.Groups["reason"].Value).Trim();
        if (detail.Length == 0)
        {
            detail = "The Publisher reported no reason.";
        }
        else if (detail.Length > MaxDetailLength)
        {
            detail = detail[..MaxDetailLength];
        }

        return new RestoreOutcome.Failed(detail);
    }

    // Anchored to the start of a line (after the optional Docker timestamp), like the FOUNDRY_REBASE line.
    [GeneratedRegex(
        @"^(?:\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2}) )?FOUNDRY_RESTORE result=(?<result>[a-z_]+)(?: (?<rest>[^\r\n]*?))?\r?$",
        RegexOptions.ExplicitCapture | RegexOptions.Multiline,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex ResultLinePattern();

    // The path is the last field and may hold spaces, so it takes the rest of the line.
    [GeneratedRegex(
        @"^(?:\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2}) )?FOUNDRY_RESTORE_REFUSED reason=(?<reason>[a-z_]+)(?: path=(?<path>[^\r\n]*?))?\r?$",
        RegexOptions.ExplicitCapture | RegexOptions.Multiline,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex RefusalLinePattern();

    [GeneratedRegex("^head=(?<head>[0-9a-f]{40}(?:[0-9a-f]{24})?) files=(?<files>[0-9]+)$", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PushedPattern();

    // The reason is the last field and may hold spaces, so it takes the rest of the line.
    [GeneratedRegex("^kind=(?<kind>permanent|transient|unreachable|refused|rejected) reason=(?<reason>.*)$", RegexOptions.ExplicitCapture | RegexOptions.Singleline, matchTimeoutMilliseconds: 1000)]
    private static partial Regex FailedPattern();
}
