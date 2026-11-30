using System.Text;

using Docker.DotNet;

using Foundry.Shared.Infrastructure.Docker;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Infrastructure.Docker.PartialLogMessageReassemblerTests;

public sealed class Append
{
    private const string Timestamp = "2026-11-30T08:47:52.123456789Z ";

    private const MultiplexedStream.TargetStream Stdout = MultiplexedStream.TargetStream.StandardOut;
    private const MultiplexedStream.TargetStream Stderr = MultiplexedStream.TargetStream.StandardError;

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void WhenLineIsSplitIntoThreePartialMessages_ReturnsItWholeWithOneLeadingTimestamp()
    {
        // Arrange
        PartialLogMessageReassembler sut = new();

        // Act
        List<string> lines =
        [
            .. sut.Append(Stdout, Utf8(Timestamp + """{"type":"res""")),
            .. sut.Append(Stdout, Utf8(Timestamp + """ult","verdict":"app""")),
            .. sut.Append(Stdout, Utf8(Timestamp + "roved\"}\n")),
        ];

        // Assert
        lines.ShouldBe([Timestamp + """{"type":"result","verdict":"approved"}""" + "\n"]);
    }

    [Fact]
    public void WhenStderrLineArrivesBetweenPartialMessagesOfStdoutLine_ReturnsBothWholeInCompletionOrder()
    {
        // Arrange
        PartialLogMessageReassembler sut = new();
        const string stderrTimestamp = "2026-11-30T08:47:52.200000000Z ";

        // Act
        List<string> lines =
        [
            .. sut.Append(Stdout, Utf8(Timestamp + "first half ")),
            .. sut.Append(Stderr, Utf8(stderrTimestamp + "warning\n")),
            .. sut.Append(Stdout, Utf8(Timestamp + "second half\n")),
        ];

        // Assert
        lines.ShouldBe(
        [
            stderrTimestamp + "warning\n",
            Timestamp + "first half second half\n",
        ]);
    }

    [Fact]
    public void WhenTwoByteCharacterStraddlesPartialMessageBoundary_KeepsTheCharacterIntact()
    {
        // Arrange
        PartialLogMessageReassembler sut = new();
        byte[] e = Utf8("é");

        // Act
        List<string> lines =
        [
            .. sut.Append(Stdout, [.. Utf8(Timestamp + "caf"), e[0]]),
            .. sut.Append(Stdout, [.. Utf8(Timestamp), e[1], .. Utf8("!\n")]),
        ];

        // Assert
        lines.ShouldBe([Timestamp + "café!\n"]);
    }

    [Fact]
    public void WhenContinuationTimestampIsSplitAcrossReads_StillRejoinsTheLine()
    {
        // Arrange
        PartialLogMessageReassembler sut = new();

        // Act
        List<string> lines =
        [
            .. sut.Append(Stdout, Utf8(Timestamp + "abc" + Timestamp[..12])),
            .. sut.Append(Stdout, Utf8(Timestamp[12..] + "def\n")),
        ];

        // Assert
        lines.ShouldBe([Timestamp + "abcdef\n"]);
    }

    [Fact]
    public void WhenLeadingTimestampIsSplitAcrossReads_StillRejoinsTheLine()
    {
        // Arrange
        PartialLogMessageReassembler sut = new();

        // Act
        List<string> lines =
        [
            .. sut.Append(Stdout, Utf8(Timestamp[..10])),
            .. sut.Append(Stdout, Utf8(Timestamp[10..] + "abc")),
            .. sut.Append(Stdout, Utf8(Timestamp + "def\n")),
        ];

        // Assert
        lines.ShouldBe([Timestamp + "abcdef\n"]);
    }

    [Fact]
    public void WhenOpenLineEndsWithWhatLooksLikeTheStartOfItsTimestamp_KeepsThoseBytesOnceSettled()
    {
        // Arrange
        PartialLogMessageReassembler sut = new();

        // Act
        List<string> lines =
        [
            .. sut.Append(Stdout, Utf8(Timestamp + "year 2026")),
            .. sut.Append(Stdout, Utf8(" ends\n")),
        ];

        // Assert
        lines.ShouldBe([Timestamp + "year 2026 ends\n"]);
    }

    [Fact]
    public void WhenContentHoldsADifferentTimestamp_LeavesTheContentUntouched()
    {
        // Arrange
        PartialLogMessageReassembler sut = new();
        string line = Timestamp + "logged at 2026-11-30T08:47:52.999999999Z done\n";

        // Act
        IReadOnlyList<string> lines = sut.Append(Stdout, Utf8(line));

        // Assert
        lines.ShouldBe([line]);
    }

    [Fact]
    public void WhenLineHasNoTimestamp_ReturnsItByteForByte()
    {
        // Arrange
        PartialLogMessageReassembler sut = new();

        // Act
        IReadOnlyList<string> lines = sut.Append(Stdout, Utf8("Cloning into '/workspace'...\nDone.\n"));

        // Assert
        lines.ShouldBe(["Cloning into '/workspace'...\n", "Done.\n"]);
    }

    [Fact]
    public void WhenEveryLineHasItsOwnTimestamp_ReturnsEachLineSeparately()
    {
        // Arrange
        PartialLogMessageReassembler sut = new();
        const string next = "2026-11-30T08:47:53.000000001Z ";

        // Act
        IReadOnlyList<string> lines = sut.Append(Stdout, Utf8(Timestamp + "one\r\n" + next + "two\n"));

        // Assert
        lines.ShouldBe([Timestamp + "one\r\n", next + "two\n"]);
    }

    [Fact]
    public void WhenLineIsNotFinished_ReturnsNothingYet()
    {
        // Arrange
        PartialLogMessageReassembler sut = new();

        // Act
        IReadOnlyList<string> lines = sut.Append(Stdout, Utf8(Timestamp + "still writing"));

        // Assert
        lines.ShouldBeEmpty();
    }
}
