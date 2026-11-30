using System.Buffers.Binary;
using System.Text;

using Docker.DotNet;
using Docker.DotNet.Models;

using Foundry.UnitTests.Fakes.Workers;

namespace Foundry.UnitTests.Shared.Infrastructure.Docker.DockerContainerRuntimeTests;

/// <summary>
/// Serves a multiplexed log in which Docker split one long stdout line into three partial log messages,
/// each carrying the first one's timestamp, with a 2-byte character across the first boundary and a
/// stderr line between the first two partial messages.
/// </summary>
internal sealed class SplitLogLineStub : StubContainerOpsBase
{
    public const string StdoutTimestamp = "2026-11-30T08:47:52.123456789Z ";
    public const string StderrTimestamp = "2026-11-30T08:47:52.200000000Z ";
    public const string StderrLine = "warning: something on stderr";

    public static readonly string StdoutLine = "{\"result\":\"" + new string('a', 30) + "é" + new string('b', 40) + "\"}";

    public override Task<MultiplexedStream> GetContainerLogsAsync(
        string id,
        bool tty,
        ContainerLogsParameters parameters,
        CancellationToken cancellationToken)
    {
        byte[] stdoutLine = Encoding.UTF8.GetBytes(StdoutLine + "\n");
        int firstBoundary = Encoding.UTF8.GetByteCount(StdoutLine[..StdoutLine.IndexOf('é', StringComparison.Ordinal)]) + 1;
        int secondBoundary = firstBoundary + 40;
        byte[] prefix = Encoding.UTF8.GetBytes(StdoutTimestamp);

        using MemoryStream log = new();
        WriteFrame(log, MultiplexedStream.TargetStream.StandardOut, [.. prefix, .. stdoutLine[..firstBoundary]]);
        WriteFrame(log, MultiplexedStream.TargetStream.StandardError, Encoding.UTF8.GetBytes(StderrTimestamp + StderrLine + "\n"));
        WriteFrame(log, MultiplexedStream.TargetStream.StandardOut, [.. prefix, .. stdoutLine[firstBoundary..secondBoundary]]);
        WriteFrame(log, MultiplexedStream.TargetStream.StandardOut, [.. prefix, .. stdoutLine[secondBoundary..]]);

        return Task.FromResult(new MultiplexedStream(new MemoryStream(log.ToArray()), true));
    }

    private static void WriteFrame(MemoryStream log, MultiplexedStream.TargetStream stream, byte[] payload)
    {
        byte[] header = new byte[8];
        header[0] = (byte)stream;
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)payload.Length);
        log.Write(header);
        log.Write(payload);
    }
}
