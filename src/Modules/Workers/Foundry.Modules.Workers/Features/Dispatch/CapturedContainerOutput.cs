using Foundry.Modules.Workers.Features.Outcome;

namespace Foundry.Modules.Workers.Features.Dispatch;

/// <summary>
/// Cuts a container's full log to what a run stores. A log that fits is kept whole. A longer one keeps the result
/// events that fall before the tail, because a later verdict-less result event must not push the verdict out of the
/// stored output, followed by the tail the outcome classification reads.
/// </summary>
internal static class CapturedContainerOutput
{
    internal const int MaxLength = 65_536;
    internal const int MaxKeptLength = 32_768;

    public static string Capture(string log)
    {
        if (log.Length <= MaxLength)
        {
            return log;
        }

        int shortestTailStart = LineStartAtOrAfter(log, log.Length - MaxKeptLength);
        List<(int Start, int End)> kept = SelectResultLines(log, shortestTailStart);
        int keptLength = kept.Sum(line => line.End - line.Start);
        int newestKeptEnd = kept.Count == 0 ? 0 : kept[0].End;
        int tailStart = LineStartAtOrAfter(log, Math.Max(log.Length - (MaxLength - keptLength), newestKeptEnd));

        System.Text.StringBuilder output = new(MaxLength);

        for (int i = kept.Count - 1; i >= 0; i--)
        {
            output.Append(log, kept[i].Start, kept[i].End - kept[i].Start);
        }

        return output.Append(log, tailStart, log.Length - tailStart).ToString();
    }

    // Result-event lines starting before the tail, newest first, stopping at the first one that does not fit.
    private static List<(int Start, int End)> SelectResultLines(string log, int shortestTailStart)
    {
        List<(int Start, int End)> kept = [];
        int budget = MaxKeptLength;
        int end = shortestTailStart;

        while (end > 0)
        {
            int start = end < 2 ? 0 : log.LastIndexOf('\n', end - 2) + 1;

            if (ContainerOutputParser.IsResultEventLine(log.AsSpan(start, end - start)))
            {
                int length = end - start;

                if (length > budget)
                {
                    break;
                }

                budget -= length;
                kept.Add((start, end));
            }

            end = start;
        }

        return kept;
    }

    private static int LineStartAtOrAfter(string log, int index)
    {
        if (index <= 0)
        {
            return 0;
        }

        if (index >= log.Length)
        {
            return log.Length;
        }

        if (log[index - 1] == '\n')
        {
            return index;
        }

        int newline = log.IndexOf('\n', index);

        return newline < 0 ? log.Length : newline + 1;
    }
}
