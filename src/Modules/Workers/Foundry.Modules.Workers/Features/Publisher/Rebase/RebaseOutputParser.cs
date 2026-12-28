using System.Globalization;
using System.Text.RegularExpressions;

using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.Modules.Workers.Features.Publisher.Rebase;

/// <summary>
/// Reads a rebase run's exit: its single <c>FOUNDRY_REBASE</c> result line. Anything else the Publisher printed is
/// diagnostics; output with no readable result line is a transient failure.
/// </summary>
internal static partial class RebaseOutputParser
{
    public const string MissingResultMessage = "The Publisher finished without reporting a rebase result.";

    private const int MaxReasonLength = 500;

    public static RebaseOutcome Parse(long exitCode, string? log)
    {
        MatchCollection lines = ResultLinePattern().Matches(log ?? string.Empty);
        string? lastLine = exitCode == 0 ? null : PublisherLogTail.LastLine(log);

        if (lines.Count != 1 || Read(lines[0]) is not { } outcome)
        {
            return new RebaseOutcome.Failed(
                exitCode == 0
                    ? MissingResultMessage
                    : string.Create(CultureInfo.InvariantCulture, $"The Publisher exited with code {exitCode} without a rebase result{(lastLine is null ? "." : $": {lastLine}")}"),
                PublishFailureKind.Transient);
        }

        return outcome;
    }

    private static RebaseOutcome? Read(Match line)
    {
        string result = line.Groups["result"].Value;
        string rest = line.Groups["rest"].Value;

        return result switch
        {
            "up_to_date" when rest.Length == 0 => new RebaseOutcome.UpToDate(),
            "clean" when rest.Length == 0 => new RebaseOutcome.Clean(),
            "conflict" when rest.Length == 0 => new RebaseOutcome.Conflict(),
            "already_upstream" when rest.Length == 0 => new RebaseOutcome.AlreadyUpstream(),
            "stale_head" when rest.Length == 0 => new RebaseOutcome.StaleHead(),
            "force_push_protected" when rest.Length == 0 => new RebaseOutcome.ForcePushProtected(),
            "not_found" when rest.Length == 0 => new RebaseOutcome.NotFound(),
            "rebased" => ReadRebased(rest),
            "failed" => ReadFailed(rest),
            _ => null,
        };
    }

    private static RebaseOutcome.Rebased? ReadRebased(string rest)
    {
        Match head = HeadPattern().Match(rest);
        return head.Success && CommitSha.TryFrom(head.Groups["head"].Value, out CommitSha sha)
            ? new RebaseOutcome.Rebased(sha)
            : null;
    }

    private static RebaseOutcome.Failed? ReadFailed(string rest)
    {
        Match failed = FailedPattern().Match(rest);
        if (!failed.Success)
        {
            return null;
        }

        PublishFailureKind? kind = failed.Groups["kind"].Value switch
        {
            "transient" => PublishFailureKind.Transient,
            "permanent" => PublishFailureKind.Permanent,
            "unreachable" => PublishFailureKind.Unreachable,
            "refused" => PublishFailureKind.Refused,
            "rejected" => PublishFailureKind.Rejected,
            _ => null,
        };

        if (kind is not { } knownKind)
        {
            return null;
        }

        string reason = SecretRedactor.Redact(failed.Groups["reason"].Value).Trim();
        if (reason.Length == 0)
        {
            reason = "The Publisher reported no reason.";
        }
        else if (reason.Length > MaxReasonLength)
        {
            reason = reason[..MaxReasonLength];
        }

        return new RebaseOutcome.Failed(reason, knownKind);
    }

    // Anchored to the start of a line (after the optional Docker timestamp), like the FOUNDRY_PUBLISH line.
    [GeneratedRegex(
        @"^(?:\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2}) )?FOUNDRY_REBASE result=(?<result>[a-z_]+)(?: (?<rest>[^\r\n]*?))?\r?$",
        RegexOptions.ExplicitCapture | RegexOptions.Multiline,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex ResultLinePattern();

    [GeneratedRegex("^head=(?<head>[0-9a-f]{40}(?:[0-9a-f]{24})?)$", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HeadPattern();

    // The reason is the last field and may hold spaces, so it takes the rest of the line.
    [GeneratedRegex("^kind=(?<kind>[a-z]+) reason=(?<reason>.*)$", RegexOptions.ExplicitCapture | RegexOptions.Singleline, matchTimeoutMilliseconds: 1000)]
    private static partial Regex FailedPattern();
}
