using System.Globalization;
using System.Text;

using Foundry.Modules.Workers.Contracts;
using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.Modules.Workers.Features.Checks;

/// <summary>
/// Reads <c>checks.sh</c>'s output. Each line may carry the timestamp prefix Docker adds to logs read with timestamps.
/// The wrapper prints exactly one <c>FOUNDRY_CHECKS_RESULT</c> line; none, more than one, or one that does not parse is
/// <see cref="ChecksRunFault.NoResult"/>.
/// </summary>
internal static class ChecksOutput
{
    /// <summary>The stored log tail is at most this many UTF-8 bytes.</summary>
    public const int LogTailMaxBytes = 64 * 1024;

    private const string ResultPrefix = "FOUNDRY_CHECKS_RESULT";
    private const string Redacted = "[redacted]";

    private const int CommandNotFoundExitCode = 127;

    /// <summary>The verdict the output's result line reports.</summary>
    public static ChecksRunResult ReadResult(string? log)
    {
        List<string> resultLines = [.. Lines(log).Where(IsResultLine)];

        if (resultLines.Count != 1)
        {
            return new ChecksRunResult.CouldNotRun(ChecksRunFault.NoResult);
        }

        string[] tokens = resultLines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..];

        return tokens switch
        {
            ["exit", string code] when TryExitCode(code, out int exitCode) => FromExitCode(exitCode),
            ["missing_script"] => new ChecksRunResult.NoChecksScript(),
            ["setup_failed", _] => new ChecksRunResult.CouldNotRun(ChecksRunFault.SetupFailed),
            ["daemon_failed", "exit", string code] when TryExitCode(code, out int exitCode) && exitCode != 0 =>
                new ChecksRunResult.CouldNotRun(ChecksRunFault.DaemonFailed),
            _ => new ChecksRunResult.CouldNotRun(ChecksRunFault.NoResult),
        };
    }

    /// <summary>
    /// The end of the output without its result line, at most <see cref="LogTailMaxBytes"/>, with
    /// <paramref name="secrets"/> and every secret <see cref="SecretRedactor"/> knows replaced.
    /// </summary>
    public static string Tail(string? log, IEnumerable<string> secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);

        string text = string.Join('\n', Lines(log).Where(line => !IsResultLine(line)));

        foreach (string secret in secrets.Where(secret => secret.Length > 0))
        {
            text = text.Replace(secret, Redacted, StringComparison.Ordinal);
        }

        text = SecretRedactor.Redact(text);
        byte[] bytes = Encoding.UTF8.GetBytes(text);

        if (bytes.Length <= LogTailMaxBytes)
        {
            return text;
        }

        // A cut inside a multi-byte character leaves continuation bytes, which decode to replacement characters.
        return Encoding.UTF8.GetString(bytes, bytes.Length - LogTailMaxBytes, LogTailMaxBytes).TrimStart('�');
    }

    private static ChecksRunResult FromExitCode(int exitCode) => exitCode switch
    {
        0 => new ChecksRunResult.Passed(),
        CommandNotFoundExitCode => new ChecksRunResult.CouldNotRun(ChecksRunFault.CommandNotFound),
        _ => new ChecksRunResult.Failed(exitCode),
    };

    private static bool TryExitCode(string token, out int exitCode) =>
        int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out exitCode);

    private static bool IsResultLine(string line) =>
        line == ResultPrefix || line.StartsWith(ResultPrefix + " ", StringComparison.Ordinal);

    private static IEnumerable<string> Lines(string? log)
    {
        if (string.IsNullOrEmpty(log))
        {
            return [];
        }

        string[] lines = log.Split('\n');
        int count = lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
        return lines.Take(count).Select(line => DockerLogLine.StripTimestamp(line.TrimEnd('\r')));
    }
}
