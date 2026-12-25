using System.Globalization;
using System.Text.RegularExpressions;

namespace Foundry.Modules.Workers.Features.Outcome;

/// <summary>
/// Reads the instant a usage limit resets from the result text of a rate-limited run.
/// </summary>
internal static partial class UsageResetTimeParser
{
    public static DateTimeOffset? TryParse(string? resultText, DateTimeOffset now)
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
                return ParseWallClockTime(normalizedTime, timezoneText, now);
            }

            if (!DateTime.TryParseExact(
                    monthText[..3],
                    "MMM",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateTime monthStart)
                || !int.TryParse(
                    wallClockMatch.Groups["day"].Value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out int day))
            {
                return null;
            }

            return ParseDatedWallClockTime(normalizedTime, timezoneText, monthStart.Month, day, now);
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

    private static DateTimeOffset? ParseWallClockTime(string timeText, string timezoneText, DateTimeOffset utcNow)
    {
        if (!TimeOnly.TryParse(timeText, CultureInfo.InvariantCulture, out TimeOnly timeOfDay))
        {
            return null;
        }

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
    private static DateTimeOffset? ParseDatedWallClockTime(
        string timeText,
        string timezoneText,
        int month,
        int day,
        DateTimeOffset utcNow)
    {
        if (!TimeOnly.TryParse(timeText, CultureInfo.InvariantCulture, out TimeOnly timeOfDay)
            || !TryResolveZone(timezoneText, out TimeZoneInfo zone))
        {
            return null;
        }

        int year = TimeZoneInfo.ConvertTime(utcNow, zone).Year;

        DateTimeOffset earliestAccepted = utcNow.AddDays(-1);

        // This year wins when the date exists and is not more than a day behind; otherwise the next year is used,
        // which also covers a date missing from this year (Feb 29 in a non-leap year).
        for (int candidateYear = year; candidateYear <= year + 1; candidateYear++)
        {
            if (!TryBuildLocal(candidateYear, month, day, timeOfDay, out DateTime local))
            {
                continue;
            }

            DateTimeOffset candidateUtc = ToUtc(local, zone);

            if (candidateUtc >= earliestAccepted || candidateYear == year + 1)
            {
                return candidateUtc;
            }
        }

        return null;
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
    // Digits are ASCII-only ([0-9], not \d, which also matches other scripts' digits) so every captured number parses.
    [GeneratedRegex(
        @"(?<!\w)(?:resets|reset\s+at)\s+(?:(?<month>Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[a-z]*\.?\s+(?<day>[0-9]{1,2}),?\s+)?(?<time>[0-9]{1,2}(?<minutes>:[0-9]{2})?\s*[ap]m)\s*\((?<timezone>[^)]+)\)",
        RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex WallClockResetTimePattern();
}
