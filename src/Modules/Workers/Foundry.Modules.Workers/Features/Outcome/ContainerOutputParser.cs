using System.Collections.Frozen;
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
    TimeProvider timeProvider) : IContainerOutputParser
{
    private const int MaxLogLength = 65_536;    // 64 KB
    private const string MaxTurnsSubtype = "error_max_turns";

    // Usage limits reset within a week, so a reset further out than a month is a misread of the text (or an
    // untrusted worker's claim) and must not pause dispatch that long; it falls back to CreditsExhausted.
    private const int MaxUsageLimitResetHorizonDays = 31;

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

        JsonObject? lastResult = ResultEventsNewestFirst(log).FirstOrDefault();

        if (lastResult is null)
        {
            return ContainsAgentEvent(log)
                ? new ContainerOutputParseResult.AgentStartedNoResultLine()
                : BootstrapSentinelOrNoResultLine(log);
        }

        JsonObject node = lastResult;

        string? terminalReason = ReadString(node["terminal_reason"]);
        int? apiErrorStatus = ReadApiErrorStatus(node);
        bool isError = ReadBool(node["is_error"]);
        string? resultText = ReadString(node["result"]);

        if (IsUsageLimit(apiErrorStatus, terminalReason))
        {
            DateTimeOffset utcNow = timeProvider.GetUtcNow();
            DateTimeOffset? resetsAt = UsageResetTimeParser.TryParse(resultText, utcNow);

            return resetsAt is not null && resetsAt.Value <= utcNow.AddDays(MaxUsageLimitResetHorizonDays)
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

        List<JsonObject> events = [.. ResultEventsNewestFirst(log)];

        if (events.Count == 0)
        {
            return null;
        }

        JsonObject node = events[0];

        string? resultText = ReadString(node["result"]);
        string? subtype = ReadString(node["subtype"]);
        bool isError = ReadBool(node["is_error"]);

        events.Reverse();
        (long durationMs, int numTurns) = SumDurationAndTurns(events);

        // total_cost_usd and modelUsage are running totals, so they are never summed: both come from one event.
        JsonObject costNode = events.LastOrDefault(HasNonZeroCost) ?? node;
        decimal? totalCostUsd = ReadDecimal(costNode["total_cost_usd"]);
        TokenUsage tokens = ModelUsageReader.Read(costNode);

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

        // The newest result event that carries a structured_output object wins, so a later verdict-less turn (a
        // background task ending after the answer) keeps the earlier verdict. A newest result that is an error
        // yields no verdict, whatever earlier events carry.
        bool first = true;

        foreach (JsonObject node in ResultEventsNewestFirst(log))
        {
            if (first && ReadBool(node["is_error"]))
            {
                return null;
            }

            first = false;

            if (node["structured_output"] is JsonObject verdict)
            {
                return verdict;
            }
        }

        return null;
    }

    private static bool HasNonZeroCost(JsonObject node)
    {
        JsonNode? cost = node["total_cost_usd"];

        return cost is not null
            && cost.GetValueKind() == JsonValueKind.Number
            && cost.GetValue<decimal>() != 0m;
    }

    // duration_ms and num_turns restart with each result event, so they are summed. A re-printed event repeats
    // its uuid and counts once.
    private static (long DurationMs, int NumTurns) SumDurationAndTurns(IEnumerable<JsonObject> eventsOldestFirst)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        long durationMs = 0;
        long numTurns = 0;

        foreach (JsonObject node in eventsOldestFirst)
        {
            string? uuid = ReadString(node["uuid"]);

            if (!string.IsNullOrEmpty(uuid) && !seen.Add(uuid))
            {
                continue;
            }

            long duration = ReadLong(node["duration_ms"]);
            durationMs = long.MaxValue - durationMs < duration ? long.MaxValue : durationMs + duration;
            numTurns = Math.Min(int.MaxValue, numTurns + ReadInt(node["num_turns"]));
        }

        return (durationMs, (int)numTurns);
    }

    public Toolchain? ParseToolchain(string? fullLog) => ToolchainLineParser.Parse(fullLog);

    public LanguageLoads? ParseLanguageRules(string? fullLog) => LanguageRulesLineParser.Parse(fullLog);

    public ClaudeSignaled? ParseClaudeSignaled(string? log) => ClaudeSignaledLineParser.Parse(log);

    public bool HasEntrypointEnd(string? containerOutput) => EntrypointEndLineParser.Found(containerOutput);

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

    // Walks the log backward and yields every line that parses as a JSON object whose "type" is "result",
    // newest first. stream-json emits one event per line; every other event type, unknown types, and partial
    // lines (a container killed mid-event) are skipped. One run can emit several result events (a
    // transient-retry resume, or a background task re-waking the session).
    private static IEnumerable<JsonObject> ResultEventsNewestFirst(string log)
    {
        return EventsNewestFirst(log, TryParseResultEvent).Select(e => e.Node);
    }

    // claude is the last process the entrypoint starts and bootstrap output goes to stderr, so any
    // stream-json event in the output proves bootstrap passed.
    private static bool ContainsAgentEvent(string log)
    {
        return EventsNewestFirst(log, TryParseEvent).Any();
    }

    private static IEnumerable<(string Line, JsonObject Node)> EventsNewestFirst(
        string log,
        Func<string, JsonObject?> tryParse)
    {
        int end = log.AsSpan().TrimEnd().Length;

        for (int i = end - 1; i >= -1; i--)
        {
            if (i >= 0 && log[i] != '\n')
            {
                continue;
            }

            string? jsonLine = StripDockerTimestampAndExtractJson(log.AsSpan()[(i + 1)..end].Trim());
            end = i;

            if (jsonLine is not null && tryParse(jsonLine) is { } node)
            {
                yield return (jsonLine, node);
            }
        }
    }

    internal static bool IsResultEventLine(ReadOnlySpan<char> line)
    {
        string? jsonLine = StripDockerTimestampAndExtractJson(line.Trim());

        return jsonLine is not null && TryParseResultEvent(jsonLine) is not null;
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
