using System.Text;

using Docker.DotNet;

using Foundry.Shared.Infrastructure.Docker;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Infrastructure.Docker.PartialLogMessageReassemblerTests;

public sealed class Complete
{
    private const string Timestamp = "2026-11-30T08:47:52.123456789Z ";

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void WhenContainerWasKilledMidLine_ReturnsTheUnterminatedLineRejoined()
    {
        // Arrange
        PartialLogMessageReassembler sut = new();
        sut.Append(MultiplexedStream.TargetStream.StandardOut, Utf8(Timestamp + "partial "));
        sut.Append(MultiplexedStream.TargetStream.StandardOut, Utf8(Timestamp + "message"));

        // Act
        IReadOnlyList<string> lines = sut.Complete();

        // Assert
        lines.ShouldBe([Timestamp + "partial message"]);
    }

    [Fact]
    public void WhenUnterminatedLineEndsInATimestampFragment_ReturnsTheFragmentAsContent()
    {
        // Arrange
        PartialLogMessageReassembler sut = new();
        sut.Append(MultiplexedStream.TargetStream.StandardError, Utf8(Timestamp + "since 2026-11"));

        // Act
        IReadOnlyList<string> lines = sut.Complete();

        // Assert
        lines.ShouldBe([Timestamp + "since 2026-11"]);
    }

    [Fact]
    public void WhenUnterminatedLineIsShorterThanATimestamp_ReturnsItUnchanged()
    {
        // Arrange
        PartialLogMessageReassembler sut = new();
        sut.Append(MultiplexedStream.TargetStream.StandardOut, Utf8("Done."));

        // Act
        IReadOnlyList<string> lines = sut.Complete();

        // Assert
        lines.ShouldBe(["Done."]);
    }

    [Fact]
    public void WhenEveryLineWasTerminated_ReturnsNothing()
    {
        // Arrange
        PartialLogMessageReassembler sut = new();
        sut.Append(MultiplexedStream.TargetStream.StandardOut, Utf8(Timestamp + "done\n"));

        // Act
        IReadOnlyList<string> lines = sut.Complete();

        // Assert
        lines.ShouldBeEmpty();
    }
}
