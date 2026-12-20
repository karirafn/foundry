using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Foundry.Modules.Credentials.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ImageBuild;
using Foundry.Shared.Infrastructure.Docker;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Outcome;

internal sealed partial class ContainerOutputParser(
    ILogger<ContainerOutputParser> logger,
    IPlanUsageWindowReader planUsageWindowReader,
    TimeProvider? timeProvider = null) : IContainerOutputParser
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private const int MaxLogLength = 65_536;    // 64 KB
    private const string MaxTurnsSubtype = "error_max_turns";

    private static readonly FrozenSet<string> UsageLimitReasons = new HashSet<string>(StringComparer.Ordinal)
    {
        "blocking_limit",
        "rapid_refill_breaker",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> TransientApiErrorPhrases = new HashSet<string>(StringComparer.Ordinal)
    {
        "API Error: Connection closed mid-response",
        "API Error: 529 Overloaded",
    }.ToFrozenSet(StringComparer.Ordinal);

    public ContainerOutputParseResult Parse(string? log)
    {
        if (string.IsNullOrWhiteSpace(log))
        {
            return new ContainerOutputParseResult.NoResultLine();
        }

        log = Tail(log);

        (string Line, JsonObject Node)? resultLine = ExtractLastResultLine(log);

        if (resultLine is null)
        {
            return ContainsAgentEvent(log)
                ? new ContainerOutputParseResult.AgentStartedNoResultLine()
                : BootstrapSentinelOrNoResultLine(log);
        }

        JsonObject node = resultLine.Value.Node;

        string? terminalReason = ReadString(node["terminal_reason"]);
        int? apiErrorStatus = ReadApiErrorStatus(node);
        bool isError = ReadBool(node["is_error"]);
        string? resultText = ReadString(node["result"]);

        if (IsUsageLimit(apiErrorStatus, terminalReason))
        {
            DateTimeOffset? resetsAt = TryParseResetTime(resultText);

            return resetsAt is not null
                ? new ContainerOutputParseResult.UsageLimited(resetsAt.Value)
                : new ContainerOutputParseResult.CreditsExhausted();
        }

        if (IsModelUnavailable(isError, resultText))
        {
            return new ContainerOutputParseResult.ModelUnavailable();
        }

        if (IsAuthInvalid(apiErrorStatus, isError, resultText, node))
        {
            return new ContainerOutputParseResult.AuthInvalid();
        }

        if (IsTransientApiError(apiErrorStatus, isError, resultText))
        {
            return new ContainerOutputParseResult.TransientApiError();
        }

        // Checked after every cause above: the turn limit is only the cutoff, so a run that also reports a
        // usage, auth or API fault is classified by that cause.
        if (string.Equals(ReadString(node["subtype"]), MaxTurnsSubtype, StringComparison.Ordinal))
        {
            return new ContainerOutputParseResult.TurnLimitReached();
        }

        if (isError)
        {
            logger.LogWarning(
                "Unclassified worker error — result text: {ResultText}",
                SanitizeForLog(resultText));
        }

        return new ContainerOutputParseResult.NormalExit();
    }

    public RunResultSummary? ParseRunResultSummary(string? log)
    {
        if (string.IsNullOrWhiteSpace(log))
        {
            return null;
        }

        log = Tail(log);

        (string Line, JsonObject Node)? resultLine = ExtractLastResultLine(log);

        if (resultLine is null)
        {
            return null;
        }

        JsonObject node = resultLine.Value.Node;

        string? resultText = ReadString(node["result"]);
        string? subtype = ReadString(node["subtype"]);
        bool isError = ReadBool(node["is_error"]);
        long durationMs = ReadLong(node["duration_ms"]);
        int numTurns = ReadInt(node["num_turns"]);
        decimal? totalCostUsd = ReadDecimal(node["total_cost_usd"]);
        TokenUsage tokens = ModelUsageReader.Read(node);

        return RunResultSummary.Create(
            resultText,
            subtype,
            isError,
            durationMs,
            numTurns,
            totalCostUsd,
            tokens);
    }

    public JsonObject? ParseStructuredOutput(string? log)
    {
        if (string.IsNullOrWhiteSpace(log))
        {
            return null;
        }

        log = Tail(log);

        // Only the last result event is read, so a transient-retry resume's verdict wins over the first run's.
        (string Line, JsonObject Node)? resultLine = ExtractLastResultLine(log);

        return resultLine?.Node["structured_output"] as JsonObject;
    }

    public Toolchain? ParseToolchain(string? fullLog) => ToolchainLineParser.Parse(fullLog);

    public LanguageLoads? ParseLanguageRules(string? fullLog) => LanguageRulesLineParser.Parse(fullLog);

    public ClaudeSignaled? ParseClaudeSignaled(string? log) => ClaudeSignaledLineParser.Parse(log);

    public RunPlanUsage? ParsePlanUsage(string? fullLog)
    {
        if (string.IsNullOrWhiteSpace(fullLog))
        {
            return null;
        }

        IEnumerable<string> jsonLines = fullLog
            .Split('\n')
            .Select(line => StripDockerTimestampAndExtractJson(line.AsSpan().Trim()))
            .OfType<string>();

        PlanUsageWindows windows = planUsageWindowReader.Read(jsonLines);

        return windows is { First: { } first, Last: { } last }
            ? new RunPlanUsage(ToPlanUsage(first), ToPlanUsage(last))
            : null;
    }

    private static PlanUsage ToPlanUsage(PlanUsageMeters meters) => new(meters.FiveHour, meters.SevenDay);

    private const int MaxLoggedResultTextLength = 200;

    // Sanitize untrusted worker output before logging to prevent log injection.
    // Strips CR and LF characters (which could forge a second log line) and caps length.
    private static string? SanitizeForLog(string? text)
    {
        if (text is null)
        {
            return null;
        }

        string sanitized = text
            .Replace('\n', ' ')
            .Replace('\r', ' ');

        if (sanitized.Length > MaxLoggedResultTextLength)
        {
            sanitized = sanitized[..MaxLoggedResultTextLength];
        }

        return sanitized;
    }

    private static bool ReadBool(JsonNode? node)
    {
        return node is not null && node.GetValueKind() == JsonValueKind.True;
    }

    private static long ReadLong(JsonNode? node)
    {
        if (node is null || node.GetValueKind() != JsonValueKind.Number)
        {
            return 0;
        }

        return node.GetValue<long>();
    }

    private static int ReadInt(JsonNode? node)
    {
        if (node is null || node.GetValueKind() != JsonValueKind.Number)
        {
            return 0;
        }

        long value = node.GetValue<long>();

        if (value < int.MinValue || value > int.MaxValue)
        {
            return 0;
        }

        return (int)value;
    }

    private static decimal? ReadDecimal(JsonNode? node)
    {
        if (node is null || node.GetValueKind() != JsonValueKind.Number)
        {
            return null;
        }

        return node.GetValue<decimal>();
    }

    private static bool IsUsageLimit(int? apiErrorStatus, string? terminalReason)
    {
        return apiErrorStatus == 429
            || (terminalReason is not null && UsageLimitReasons.Contains(terminalReason));
    }

    // The CLI reports a failed OAuth token refresh before any API call is made, so the real
    // result line carries api_error_status: null and no error object — only is_error: true and a
    // result text starting with this prefix, e.g.
    // {"type":"result","subtype":"success","is_error":true,"api_error_status":null,
    //  "result":"Failed to authenticate: OAuth session expired and could not be refreshed"}
    // The prefix is matched only when is_error is true, so an agent's successful summary that
    // merely quotes the phrase is never treated as an auth failure.
    private const string FailedToAuthenticatePrefix = "Failed to authenticate:";

    private static bool IsAuthInvalid(int? apiErrorStatus, bool isError, string? resultText, JsonNode node)
    {
        if (apiErrorStatus == 401)
        {
            return true;
        }

        if (isError
            && resultText is not null
            && resultText.TrimStart().StartsWith(FailedToAuthenticatePrefix, StringComparison.Ordinal))
        {
            return true;
        }

        // Defence-in-depth for an API-level rejection surfaced as an Anthropic error body
        // (error.type == "authentication_error"); the token-refresh fixture above carries neither
        // this nor a 401, which is why the result-text prefix check exists.
        string? errorType = ReadString(node["error"]?["type"]);

        return errorType is not null
            && string.Equals(errorType, "authentication_error", StringComparison.Ordinal);
    }

    // The CLI does not validate the model until its first request. When the API rejects it, the result line carries
    // is_error: true and a result text such as
    // "There's an issue with the selected model (claude-x). It may not exist or you may not have access to it. Run
    // /model to pick a different model." Matched only when is_error is true, so an agent's summary quoting the
    // phrase is never mistaken for it. Both the straight and the typographic apostrophe are accepted.
    private static readonly string[] ModelUnavailablePhrases =
    [
        "There's an issue with the selected model",
        "There\u2019s an issue with the selected model",
    ];

    private static bool IsModelUnavailable(bool isError, string? resultText)
    {
        if (!isError || resultText is null)
        {
            return false;
        }

        foreach (string phrase in ModelUnavailablePhrases)
        {
            if (resultText.Contains(phrase, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTransientApiError(int? apiErrorStatus, bool isError, string? resultText)
    {
        if (apiErrorStatus is >= 500 and <= 599)
        {
            return true;
        }

        if (isError && resultText is not null)
        {
            foreach (string phrase in TransientApiErrorPhrases)
            {
                if (resultText.Contains(phrase, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string? ReadString(JsonNode? node)
    {
        return node is not null && node.GetValueKind() == JsonValueKind.String
            ? node.GetValue<string>()
            : null;
    }

    private static int? ReadApiErrorStatus(JsonNode node)
    {
        JsonNode? statusNode = node["api_error_status"];

        if (statusNode is null)
        {
            return null;
        }

        if (statusNode.GetValueKind() == JsonValueKind.Number)
        {
            long asLong = statusNode.GetValue<long>();

            if (asLong < int.MinValue || asLong > int.MaxValue)
            {
                return null;
            }

            return (int)asLong;
        }

        if (statusNode.GetValueKind() == JsonValueKind.String
            && int.TryParse(statusNode.GetValue<string>(), out int parsed))
        {
            return parsed;
        }

        return null;
    }

    // Walks the log backward and returns the last line that parses as a JSON object whose
    // "type" is "result". stream-json emits one event per line; every other event type, unknown
    // types, and partial lines (a container killed mid-event) are skipped. One run can emit
    // several result events (a transient-retry resume, or a background subagent re-waking the
    // session), and the last one wins.
    private static (string Line, JsonObject Node)? ExtractLastResultLine(string log)
    {
        return FindLastEvent(log, TryParseResultEvent);
    }

    // claude is the last process the entrypoint starts and bootstrap output goes to stderr, so any
    // stream-json event in the output proves bootstrap passed.
    private static bool ContainsAgentEvent(string log)
    {
        return FindLastEvent(log, TryParseEvent) is not null;
    }

    private static (string Line, JsonObject Node)? FindLastEvent(string log, Func<string, JsonObject?> tryParse)
    {
        ReadOnlySpan<char> span = log.AsSpan().TrimEnd();
        int end = span.Length;

        for (int i = span.Length - 1; i >= -1; i--)
        {
            if (i >= 0 && span[i] != '\n')
            {
                continue;
            }

            ReadOnlySpan<char> candidate = span[(i + 1)..end].Trim();
            end = i;

            string? jsonLine = StripDockerTimestampAndExtractJson(candidate);

            if (jsonLine is not null && tryParse(jsonLine) is { } node)
            {
                return (jsonLine, node);
            }
        }

        return null;
    }

    private static JsonObject? TryParseResultEvent(string jsonLine)
    {
        // Cheap pre-filter: most stream-json lines are not result events, so skip the full parse.
        if (!jsonLine.Contains("\"result\"", StringComparison.Ordinal))
        {
            return null;
        }

        return TryParseEvent(jsonLine) is { } obj
            && string.Equals(ReadString(obj["type"]), "result", StringComparison.Ordinal)
                ? obj
                : null;
    }

    // A stream-json event is a JSON object with a string "type"; anything else is not claude's output.
    private static JsonObject? TryParseEvent(string jsonLine)
    {
        JsonNode? node;

        try
        {
            node = JsonNode.Parse(jsonLine);
        }
        catch (JsonException)
        {
            return null;
        }

        return node is JsonObject obj && ReadString(obj["type"]) is not null
            ? obj
            : null;
    }

    // Cuts the log to its last MaxLogLength characters. A cut that lands mid-line leaves a partial
    // first line, which is dropped so no line-anchored match can start at the cut.
    private static string Tail(string log)
    {
        if (log.Length <= MaxLogLength)
        {
            return log;
        }

        int cut = log.Length - MaxLogLength;

        if (log[cut - 1] == '\n')
        {
            return log[cut..];
        }

        int firstNewline = log.IndexOf('\n', cut);

        return firstNewline < 0 ? string.Empty : log[(firstNewline + 1)..];
    }

    private static string? StripDockerTimestampAndExtractJson(ReadOnlySpan<char> candidate)
    {
        if (candidate.IsEmpty)
        {
            return null;
        }

        if (candidate[0] == '{')
        {
            return candidate.ToString();
        }

        // Strip optional Docker RFC3339Nano timestamp prefix (e.g. "2026-06-29T21:24:05.123456789Z ")
        (string prefix, string body) = DockerLogLine.Split(candidate.ToString());

        if (prefix.Length == 0)
        {
            return null;
        }

        ReadOnlySpan<char> afterTimestamp = body.AsSpan().TrimStart();

        if (!afterTimestamp.IsEmpty && afterTimestamp[0] == '{')
        {
            return afterTimestamp.ToString();
        }

        return null;
    }

    private DateTimeOffset? TryParseResetTime(string? resultText)
    {
        if (resultText is null)
        {
            return null;
        }

        Match isoMatch = Iso8601ResetTimePattern().Match(resultText);

        if (isoMatch.Success && DateTimeOffset.TryParse(
            isoMatch.Value,
            null,
            DateTimeStyles.RoundtripKind,
            out DateTimeOffset parsed))
        {
            return parsed;
        }

        Match wallClockMatch = WallClockResetTimePattern().Match(resultText);

        if (wallClockMatch.Success)
        {
            string timeText = wallClockMatch.Groups["time"].Value;
            string minutesText = wallClockMatch.Groups["minutes"].Value;
            string timezoneText = wallClockMatch.Groups["timezone"].Value;

            // When minutes are absent (bare hour like "3pm"), insert ":00" before the am/pm suffix
            // so TimeOnly.TryParse receives a valid "3:00pm" form.
            string normalizedTime = string.IsNullOrEmpty(minutesText)
                ? NormalizedBareHourTime(timeText)
                : timeText;

            string monthText = wallClockMatch.Groups["month"].Value;

            if (monthText.Length == 0)
            {
                return ParseWallClockTime(normalizedTime, timezoneText);
            }

            int month = DateTime
                .ParseExact(monthText[..3], "MMM", CultureInfo.InvariantCulture)
                .Month;
            int day = int.Parse(wallClockMatch.Groups["day"].Value, CultureInfo.InvariantCulture);

            return ParseDatedWallClockTime(normalizedTime, timezoneText, month, day);
        }

        return null;
    }

    // Converts a bare-hour am/pm form ("3pm", "3 pm", "12am") to a form TimeOnly.TryParse accepts ("3:00pm", "12:00am").
    // Inserts ":00" immediately before the am/pm suffix, trimming any whitespace between the digit and the suffix.
    private static string NormalizedBareHourTime(string timeText)
    {
        // Find where the am/pm starts (after the digit part, possibly with whitespace)
        int suffixIndex = timeText.IndexOfAny(['a', 'p', 'A', 'P']);

        if (suffixIndex < 0)
        {
            return timeText;
        }

        // Trim trailing whitespace off the digit portion so "3 pm" produces "3:00pm", not "3 :00pm"
        return timeText[..suffixIndex].TrimEnd() + ":00" + timeText[suffixIndex..];
    }

    private DateTimeOffset? ParseWallClockTime(string timeText, string timezoneText)
    {
        if (!TimeOnly.TryParse(timeText, CultureInfo.InvariantCulture, out TimeOnly timeOfDay))
        {
            return null;
        }

        DateTimeOffset utcNow = _timeProvider.GetUtcNow();

        if (string.Equals(timezoneText, "UTC", StringComparison.OrdinalIgnoreCase))
        {
            DateTimeOffset today = new(utcNow.Date, TimeSpan.Zero);
            DateTimeOffset candidate = today.Add(timeOfDay.ToTimeSpan());

            if (candidate <= utcNow)
            {
                candidate = candidate.AddDays(1);
            }

            return candidate;
        }

        if (!TryResolveZone(timezoneText, out TimeZoneInfo zone))
        {
            return null;
        }

        DateTimeOffset nowInZone = TimeZoneInfo.ConvertTime(utcNow, zone);
        DateTime todayInZone = nowInZone.Date;
        DateTime candidateInZone = todayInZone.Add(timeOfDay.ToTimeSpan());
        DateTimeOffset candidateUtc = ToUtc(candidateInZone, zone);

        if (candidateUtc <= utcNow)
        {
            candidateUtc = ToUtc(candidateInZone.AddDays(1), zone);
        }

        return candidateUtc;
    }

    // A dated reset ("Dec 20, 10am") names no year, so the year is inferred: the current year in the zone, rolled to
    // the next when that instant is more than a day behind now. A reset earlier today stays as-is.
    private DateTimeOffset? ParseDatedWallClockTime(string timeText, string timezoneText, int month, int day)
    {
        if (!TimeOnly.TryParse(timeText, CultureInfo.InvariantCulture, out TimeOnly timeOfDay)
            || !TryResolveZone(timezoneText, out TimeZoneInfo zone))
        {
            return null;
        }

        DateTimeOffset utcNow = _timeProvider.GetUtcNow();
        int year = TimeZoneInfo.ConvertTime(utcNow, zone).Year;

        if (!TryBuildLocal(year, month, day, timeOfDay, out DateTime local))
        {
            return null;
        }

        DateTimeOffset candidateUtc = ToUtc(local, zone);

        if (candidateUtc < utcNow.AddDays(-1))
        {
            if (!TryBuildLocal(year + 1, month, day, timeOfDay, out local))
            {
                return null;
            }

            candidateUtc = ToUtc(local, zone);
        }

        return candidateUtc;
    }

    private static bool TryBuildLocal(int year, int month, int day, TimeOnly timeOfDay, out DateTime local)
    {
        local = default;

        if (day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        local = new DateTime(year, month, day).Add(timeOfDay.ToTimeSpan());

        return true;
    }

    private static bool TryResolveZone(string timezoneText, out TimeZoneInfo zone)
    {
        zone = TimeZoneInfo.Utc;

        if (string.Equals(timezoneText, "UTC", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // IANA timezone — look up via timezone database
        // Cap length before BCL lookup: real IANA IDs are well under 64 chars; anything longer is garbage input
        if (timezoneText.Length > 64)
        {
            return false;
        }

        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(timezoneText);

            return true;
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
            // Unknown or malformed timezone string — defence-in-depth for FindSystemTimeZoneById.
            return false;
        }
    }

    // Guard against DST spring-forward gap: a time falling in the gap is invalid for ConvertTimeToUtc
    // and would throw ArgumentException. Advance past the gap (by 1 hour) so the conversion always
    // receives a valid local time — a real reset at 2:30am during the spring-forward resolves to 3:30am.
    private static DateTimeOffset ToUtc(DateTime local, TimeZoneInfo zone)
    {
        DateTime valid = zone.IsInvalidTime(local) ? local.AddHours(1) : local;

        return TimeZoneInfo.ConvertTimeToUtc(valid, zone);
    }

    private const int MaxBootstrapDetailLength = 500;

    private static ContainerOutputParseResult BootstrapSentinelOrNoResultLine(string log)
    {
        if (FindBootstrapSentinel(log) is not { } sentinel)
        {
            return new ContainerOutputParseResult.NoResultLine();
        }

        Match packageSources = PackageSourcesSentinelPattern().Match(sentinel);

        if (packageSources.Success)
        {
            return new ContainerOutputParseResult.PackageSourceUnreachable(packageSources.Groups["detail"].Value);
        }

        Match packageRestore = PackageRestoreSentinelPattern().Match(sentinel);

        return packageRestore.Success
            ? new ContainerOutputParseResult.PackageRestoreFailed(packageRestore.Groups["detail"].Value)
            : new ContainerOutputParseResult.WorkerBootstrapFailed(sentinel);
    }

    /// <summary>
    /// The first bootstrap-failure sentinel a container printed (the worker entrypoint or the Publisher), capped; or
    /// <see langword="null"/> when it printed none.
    /// </summary>
    internal static string? FindBootstrapSentinel(string log)
    {
        Match match = BootstrapSentinelPattern().Match(log);

        if (!match.Success)
        {
            return null;
        }

        string detail = match.Groups["marker"].Value.Trim();

        return detail.Length > MaxBootstrapDetailLength ? detail[..MaxBootstrapDetailLength] : detail;
    }

    [GeneratedRegex(
        @"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})",
        RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex Iso8601ResetTimePattern();

    // Matches both "resets <time> (UTC|IANA)" and "reset at <time> (UTC|IANA)".
    // Minutes are optional — a bare hour like "3pm" is captured without ":MM" in the <minutes> group,
    // and the caller defaults minutes to 00 when the group is empty.
    // The timezone group is REQUIRED — a bare "resets 11:59pm" with no zone falls through.
    // An optional "<Mon> <d>, " date (English month, abbreviated or full) may precede the time.
    [GeneratedRegex(
        @"(?<!\w)(?:resets|reset\s+at)\s+(?:(?<month>Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[a-z]*\.?\s+(?<day>\d{1,2}),?\s+)?(?<time>\d{1,2}(?<minutes>:\d{2})?\s*[ap]m)\s*\((?<timezone>[^)]+)\)",
        RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex WallClockResetTimePattern();

    // Anchored to the start of a line (after the optional Docker timestamp), so text that merely quotes
    // the marker, such as a shell command echoing it, is not the entrypoint emitting it.
    [GeneratedRegex(
        @"^(?:\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2}) )?(?<marker>FOUNDRY_BOOTSTRAP_FAILED stage=(?:clone|unreachable|fetch|refused|rejected|auth|branch|managed-settings|role|package-sources|package-restore)[^\n]*)",
        RegexOptions.ExplicitCapture | RegexOptions.Multiline,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex BootstrapSentinelPattern();

    [GeneratedRegex(
        @"^FOUNDRY_BOOTSTRAP_FAILED stage=package-sources detail=(?<detail>.*)$",
        RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex PackageSourcesSentinelPattern();

    [GeneratedRegex(
        @"^FOUNDRY_BOOTSTRAP_FAILED stage=package-restore detail=(?<detail>.*)$",
        RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex PackageRestoreSentinelPattern();
}
