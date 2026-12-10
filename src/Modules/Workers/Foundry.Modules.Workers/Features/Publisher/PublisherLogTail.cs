using System.Text.RegularExpressions;

using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.Modules.Workers.Features.Publisher;

internal static partial class PublisherLogTail
{
    public const int MaxLineLength = 500;

    // The line is the only account of a failure the Publisher's script never reported, so it is redacted before it can
    // reach a failure reason.
    public static string? LastLine(string? log)
    {
        if (string.IsNullOrWhiteSpace(log))
        {
            return null;
        }

        string? last = log.Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .LastOrDefault(line => !string.IsNullOrWhiteSpace(line));

        if (last is null)
        {
            return null;
        }

        string redacted = SecretRedactor.Redact(TimestampPrefixPattern().Replace(last, string.Empty, 1).Trim()).Trim();

        if (redacted.Length == 0)
        {
            return null;
        }

        return redacted.Length > MaxLineLength ? redacted[..MaxLineLength] : redacted;
    }

    [GeneratedRegex(
        @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2}) ",
        RegexOptions.None,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex TimestampPrefixPattern();
}
