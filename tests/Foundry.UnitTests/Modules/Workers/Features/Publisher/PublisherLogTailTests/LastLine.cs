using Foundry.Modules.Workers.Features.Publisher;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publisher.PublisherLogTailTests;

public sealed class LastLine
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \r\n\n  \n")]
    public void AnEmptyOrWhitespaceLog_ReturnsNothing(string? log)
    {
        PublisherLogTail.LastLine(log).ShouldBeNull();
    }

    [Fact]
    public void ReturnsTheLastNonEmptyLine()
    {
        PublisherLogTail.LastLine("first\nsecond\r\n\n  \n").ShouldBe("second");
    }

    [Fact]
    public void ATimestampedLine_ReturnsWithoutItsTimestamp()
    {
        PublisherLogTail.LastLine("2026-12-10T08:37:08.65Z exec /x: argument list too long\n").ShouldBe("exec /x: argument list too long");
    }

    [Fact]
    public void AnUntimestampedLine_ReturnsAsItIs()
    {
        PublisherLogTail.LastLine("exec /x: argument list too long").ShouldBe("exec /x: argument list too long");
    }

    [Fact]
    public void ALineOverTheCap_IsCutToTheCap()
    {
        PublisherLogTail.LastLine(new string('a', PublisherLogTail.MaxLineLength + 50))!.Length.ShouldBe(PublisherLogTail.MaxLineLength);
    }

    [Fact]
    public void ALineHoldingAToken_ReturnsWithoutTheToken()
    {
        string token = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789";

        PublisherLogTail.LastLine($"failed with {token}\n").ShouldNotBeNull().ShouldNotContain(token);
    }
}
