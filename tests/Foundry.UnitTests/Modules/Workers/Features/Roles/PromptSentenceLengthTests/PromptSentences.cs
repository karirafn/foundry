using System.Text.RegularExpressions;

namespace Foundry.UnitTests.Modules.Workers.Features.Roles.PromptSentenceLengthTests;

/// <summary>Splits prompt text into sentences and counts their words, for the sentence-length cap on Foundry-written prompts.</summary>
internal static partial class PromptSentences
{
    private static readonly string[] Abbreviations = ["e.g.", "i.e.", "etc.", "vs."];

    private const string CodeSpanToken = "\u0001";

    public static int WordCount(string sentence) =>
        sentence.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    public static IReadOnlyList<string> Split(string text)
    {
        string withoutFences = FencedBlock().Replace(text.Replace("\r\n", "\n", StringComparison.Ordinal), "\n\n");
        List<string> sentences = [];

        foreach (string unit in Units(withoutFences))
        {
            sentences.AddRange(SplitUnit(unit));
        }

        return sentences;
    }

    private static List<string> Units(string text)
    {
        List<string> units = [];
        List<string> current = [];

        void Flush()
        {
            if (current.Count > 0)
            {
                units.Add(string.Join(' ', current));
                current.Clear();
            }
        }

        bool inFrontMatter = false;
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.Trim();

            if (i == 0 && trimmed == "---")
            {
                inFrontMatter = true;
                continue;
            }

            if (inFrontMatter)
            {
                if (trimmed == "---")
                {
                    inFrontMatter = false;
                }
                else if (trimmed.Length > 0)
                {
                    units.Add(trimmed);
                }

                continue;
            }

            if (trimmed.Length == 0)
            {
                Flush();
            }
            else if (trimmed.StartsWith('#') || ListMarker().IsMatch(line))
            {
                Flush();
                current.Add(trimmed);
                if (trimmed.StartsWith('#'))
                {
                    Flush();
                }
            }
            else
            {
                current.Add(trimmed);
            }
        }

        Flush();
        return units;
    }

    private static List<string> SplitUnit(string unit)
    {
        List<string> spans = [];
        string masked = InlineCode().Replace(unit, match =>
        {
            spans.Add(match.Value);
            return CodeSpanToken;
        });

        List<string> sentences = [];
        int start = 0;
        for (int i = 0; i < masked.Length; i++)
        {
            char c = masked[i];
            if (c is not ('.' or '?' or '!'))
            {
                continue;
            }

            bool atEnd = i == masked.Length - 1;
            if (!atEnd && !char.IsWhiteSpace(masked[i + 1]))
            {
                continue;
            }

            if (c == '.' && EndsWithNonBoundary(masked.AsSpan(start, i + 1 - start)))
            {
                continue;
            }

            sentences.Add(masked[start..(i + 1)]);
            start = i + 1;
        }

        sentences.Add(masked[start..]);

        int next = 0;
        return
        [
            .. sentences
                .Select(sentence => CodeSpanTokenPattern().Replace(sentence, _ => spans[next++]).Trim())
                .Where(sentence => sentence.Length > 0),
        ];
    }

    private static bool EndsWithNonBoundary(ReadOnlySpan<char> sentenceSoFar)
    {
        string text = sentenceSoFar.ToString();
        string lastToken = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[^1];
        return Abbreviations.Contains(lastToken, StringComparer.OrdinalIgnoreCase)
            || Abbreviations.Any(a => lastToken.EndsWith("(" + a, StringComparison.OrdinalIgnoreCase))
            || (SingleInitial().IsMatch(lastToken) && (!char.IsDigit(lastToken.TrimStart((char)40)[0]) || text.AsSpan().Trim().SequenceEqual(lastToken)));
    }

    [GeneratedRegex(@"```.*?```", RegexOptions.Singleline, matchTimeoutMilliseconds: 1000)]
    private static partial Regex FencedBlock();

    [GeneratedRegex(@"`[^`\n]*`", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex InlineCode();

    [GeneratedRegex("\u0001", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CodeSpanTokenPattern();

    [GeneratedRegex(@"^\s*(?:[-*]|\d+\.)\s", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ListMarker();

    [GeneratedRegex(@"^\(?(?:[A-Z]|\d+)\.$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SingleInitial();
}
