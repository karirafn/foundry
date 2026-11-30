using System.Buffers;
using System.Text;

using Docker.DotNet;

namespace Foundry.Shared.Infrastructure.Docker;

/// <summary>
/// Rebuilds container log lines that Docker split into partial log messages, from logs read with
/// <c>Timestamps = true</c>. Each output stream keeps its own unfinished line, so a stderr line that
/// arrives between two partial messages of a stdout line does not break either; lines come back in
/// completion order, each ending as it did in the source. Bytes are decoded as UTF-8 only once a line
/// is whole, so a multi-byte character across a partial-message boundary stays intact.
/// </summary>
internal sealed class PartialLogMessageReassembler
{
    // RFC3339Nano with a "+hh:mm" offset and a space is 36 bytes; the margin allows longer fractions.
    private const int MaxTimestampPrefixLength = 64;

    private readonly Dictionary<MultiplexedStream.TargetStream, StreamLine> _lines = [];

    /// <summary>
    /// Takes the next bytes read from <paramref name="stream"/> and returns every line they complete,
    /// each with its trailing <c>'\n'</c>.
    /// </summary>
    public IReadOnlyList<string> Append(MultiplexedStream.TargetStream stream, ReadOnlySpan<byte> bytes)
    {
        if (!_lines.TryGetValue(stream, out StreamLine? line))
        {
            line = new StreamLine();
            _lines[stream] = line;
        }

        List<string> completed = [];
        line.Append(bytes, completed);
        return completed;
    }

    /// <summary>
    /// Ends the log: returns each stream's unterminated line, with no <c>'\n'</c> added.
    /// </summary>
    public IReadOnlyList<string> Complete()
    {
        List<string> completed = [];
        foreach (StreamLine line in _lines.Values)
        {
            string? unterminated = line.Complete();
            if (unterminated is not null)
            {
                completed.Add(unterminated);
            }
        }

        _lines.Clear();
        return completed;
    }

    private sealed class StreamLine
    {
        private readonly ArrayBufferWriter<byte> _content = new();
        private byte[] _unprocessed = [];

        // null until the start of the current line is read; empty when the line has no timestamp prefix.
        private byte[]? _prefix;

        public void Append(ReadOnlySpan<byte> bytes, List<string> completed)
        {
            byte[] input = [.. _unprocessed, .. bytes];
            int position = 0;

            while (position < input.Length)
            {
                if (_prefix is null)
                {
                    _prefix = ReadPrefix(input.AsSpan(position), endOfStream: false);
                    if (_prefix is null)
                    {
                        break;
                    }

                    _content.Write(_prefix);
                    position += _prefix.Length;
                    continue;
                }

                ReadOnlySpan<byte> rest = input.AsSpan(position);
                int newline = rest.IndexOf((byte)'\n');
                if (newline < 0)
                {
                    position += CopyContent(rest, lineIsOpen: true);
                    break;
                }

                position += CopyContent(rest[..(newline + 1)], lineIsOpen: false);
                completed.Add(TakeLine());
            }

            _unprocessed = input[position..];
        }

        public string? Complete()
        {
            ReadOnlySpan<byte> rest = _unprocessed;
            _unprocessed = [];

            if (_prefix is null && !rest.IsEmpty)
            {
                _prefix = ReadPrefix(rest, endOfStream: true) ?? [];
                _content.Write(_prefix);
                rest = rest[_prefix.Length..];
            }

            CopyContent(rest, lineIsOpen: false);
            return _content.WrittenCount == 0 ? null : TakeLine();
        }

        private string TakeLine()
        {
            string line = Encoding.UTF8.GetString(_content.WrittenSpan);
            _content.ResetWrittenCount();
            _prefix = null;
            return line;
        }

        // Docker's log copier (moby daemon/logger/copier.go) splits a line longer than its buffer into
        // partial log messages and stamps every one with the first one's timestamp (partialTS). Read
        // with Timestamps = true, each partial message after the first therefore starts with an exact
        // copy of the line's own leading prefix, which is what is cut out here. A line whose content
        // holds that same nanosecond timestamp followed by a space would lose it too; a different
        // timestamp is never touched.
        private int CopyContent(ReadOnlySpan<byte> segment, bool lineIsOpen)
        {
            ReadOnlySpan<byte> prefix = _prefix;
            if (prefix.IsEmpty)
            {
                _content.Write(segment);
                return segment.Length;
            }

            int consumed = 0;
            ReadOnlySpan<byte> rest = segment;
            int match;
            while ((match = rest.IndexOf(prefix)) >= 0)
            {
                _content.Write(rest[..match]);
                rest = rest[(match + prefix.Length)..];
                consumed += match + prefix.Length;
            }

            int held = lineIsOpen ? HeldBackLength(rest, prefix) : 0;
            _content.Write(rest[..^held]);
            return consumed + rest.Length - held;
        }

        // The longest tail of an open line that could be the start of a continuation prefix still
        // being read; it waits for the next read to settle it.
        private static int HeldBackLength(ReadOnlySpan<byte> rest, ReadOnlySpan<byte> prefix)
        {
            for (int length = Math.Min(rest.Length, prefix.Length - 1); length > 0; length--)
            {
                if (rest[^length..].SequenceEqual(prefix[..length]))
                {
                    return length;
                }
            }

            return 0;
        }

        // Returns the line's timestamp prefix, empty when the line has none, or null when more bytes
        // are needed to tell.
        private static byte[]? ReadPrefix(ReadOnlySpan<byte> lineStart, bool endOfStream)
        {
            ReadOnlySpan<byte> head = lineStart[..Math.Min(lineStart.Length, MaxTimestampPrefixLength)];
            int end = head.IndexOfAny((byte)' ', (byte)'\n');
            if (end < 0)
            {
                return endOfStream || lineStart.Length >= MaxTimestampPrefixLength ? [] : null;
            }

            if (head[end] != (byte)' ')
            {
                return [];
            }

            ReadOnlySpan<byte> candidate = head[..(end + 1)];
            string prefix = DockerLogLine.Split(Encoding.Latin1.GetString(candidate)).Prefix;
            return prefix.Length == candidate.Length ? candidate.ToArray() : [];
        }
    }
}
