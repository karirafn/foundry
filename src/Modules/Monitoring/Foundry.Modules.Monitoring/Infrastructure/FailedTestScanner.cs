using System.Text;
using System.Text.RegularExpressions;

using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Monitoring.Infrastructure;

/// <summary>
/// Collects the tests a CI job log reports as failed, each with its assertion message, from the two formats
/// <c>dotnet test</c> prints. VSTest prints <c>Failed &lt;name&gt; [&lt;duration&gt;]</c>, then the message between
/// <c>Error Message:</c> and <c>Stack Trace:</c>. Microsoft.Testing.Platform prints
/// <c>failed &lt;name&gt; (&lt;duration&gt;)</c>, then the message as indented lines up to the first stack frame.
/// Lines are fed one at a time; memory stays bounded by <see cref="MaxTests"/> messages of about
/// <see cref="MaxMessageBytes"/> each.
/// </summary>
internal sealed partial class FailedTestScanner
{
    /// <summary>The most failed tests kept; the earliest win.</summary>
    public const int MaxTests = 200;

    /// <summary>A message stops taking lines once it holds this many bytes.</summary>
    public const int MaxMessageBytes = 1024;

    private readonly List<FailedTest> _tests = [];
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly StringBuilder _message = new();
    private string? _name;
    private Section _section;

    private enum Section
    {
        None,
        VsTestAwaitingMessage,
        VsTestMessage,
        TestingPlatformMessage,
    }

    /// <summary>Whether <see cref="MaxTests"/> tests are kept, so further lines are ignored.</summary>
    public bool IsFull => _tests.Count >= MaxTests;

    /// <summary>Feeds the next line of a log, without its newline.</summary>
    public void AddLine(string rawLine)
    {
        if (IsFull)
        {
            return;
        }

        string line = Clean(rawLine);
        Match vsTest = VsTestFailedPattern().Match(line);
        if (vsTest.Success)
        {
            StartTest(vsTest.Groups["name"].Value, Section.VsTestAwaitingMessage);
            return;
        }

        Match testingPlatform = TestingPlatformFailedPattern().Match(line);
        if (testingPlatform.Success)
        {
            StartTest(testingPlatform.Groups["name"].Value, Section.TestingPlatformMessage);
            return;
        }

        if (!ContinueTest(line))
        {
            EndTest();
        }
    }

    /// <summary>
    /// Feeds a run of the log's lines. A test being read when the text starts or ends is kept as read so far, so lines
    /// from different parts of the log never join into one message.
    /// </summary>
    public void AddText(string text)
    {
        EndTest();
        foreach (string line in text.Split('\n'))
        {
            AddLine(line);
        }

        EndTest();
    }

    /// <summary>Ends the current run of lines and returns the failed tests in the order they were read.</summary>
    public IReadOnlyList<FailedTest> Complete()
    {
        EndTest();
        return _tests;
    }

    // Returns whether the line belongs to the test being read; a line that does not ends it.
    private bool ContinueTest(string line)
    {
        string trimmed = line.Trim();
        switch (_section)
        {
            case Section.VsTestAwaitingMessage when trimmed == "Error Message:":
                _section = Section.VsTestMessage;
                return true;
            case Section.VsTestMessage when trimmed == "Stack Trace:":
                EndTest();
                return true;
            case Section.VsTestMessage:
                AppendMessageLine(trimmed);
                return true;
            case Section.TestingPlatformMessage
                when trimmed.Length > 0 && char.IsWhiteSpace(line[0]) && !trimmed.StartsWith("at ", StringComparison.Ordinal):
                AppendMessageLine(trimmed);
                return true;
            default:
                return false;
        }
    }

    private void StartTest(string name, Section section)
    {
        EndTest();
        _name = name.Trim();
        _section = section;
        _message.Clear();
    }

    private void AppendMessageLine(string line)
    {
        if (Encoding.UTF8.GetByteCount(_message.ToString()) >= MaxMessageBytes)
        {
            return;
        }

        if (_message.Length > 0)
        {
            _message.Append('\n');
        }

        _message.Append(line);
    }

    private void EndTest()
    {
        if (_name is not null && _names.Add(_name) && !IsFull)
        {
            _tests.Add(new FailedTest(_name, _message.ToString().Trim('\n')));
        }

        _name = null;
        _section = Section.None;
        _message.Clear();
    }

    private static string Clean(string line) =>
        ActionsTimestampPattern().Replace(TerminalControlPattern().Replace(line, string.Empty), string.Empty, 1);

    // The same escapes the prompt strips from a log tail: CSI, OSC and two-byte escapes, and carriage returns.
    [GeneratedRegex(
        @"\x1B\[[0-?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(?:\x07|\x1B\\)?|\x1B[@-Z\\-_]|\r",
        RegexOptions.None,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex TerminalControlPattern();

    [GeneratedRegex(
        @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?Z ?",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex ActionsTimestampPattern();

    // A duration such as "193 ms", "< 1 ms", "1s 20ms" or "00:00:01.23", so a sentence that happens to start with
    // "failed" and end in a bracket is not taken for a test.
    private const string Duration = @"<?\s*\d+(?:[.:,]\d+)*\s*(?:[a-zµ]{1,3})?(?:\s+\d+(?:[.:,]\d+)*\s*[a-zµ]{1,3})*";

    [GeneratedRegex(
        @"^\s*Failed\s+(?<name>\S.*?)\s+\[" + Duration + @"\]\s*$",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex VsTestFailedPattern();

    [GeneratedRegex(
        @"^\s*failed\s+(?<name>\S.*?)\s+\(" + Duration + @"\)\s*$",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex TestingPlatformFailedPattern();
}
