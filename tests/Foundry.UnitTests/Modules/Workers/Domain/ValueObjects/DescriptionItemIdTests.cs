using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects;

public sealed class DescriptionItemIdTests
{
    [Theory]
    [InlineData("D1", 1)]
    [InlineData("D8", 8)]
    public void TryParse_AnIdInRange_ReadsItsNumber(string text, int number) =>
        DescriptionItemId.TryParse(text).ShouldNotBeNull().Number.ShouldBe(number);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("D0")]
    [InlineData("D9")]
    [InlineData("d1")]
    [InlineData("D10")]
    [InlineData(" D1")]
    [InlineData("１")]
    public void TryParse_AnythingElse_ReturnsNull(string? text) =>
        DescriptionItemId.TryParse(text).ShouldBeNull();

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void For_ANumberOutOfRange_ReturnsNull(int number) =>
        DescriptionItemId.For(number).ShouldBeNull();

    [Fact]
    public void For_ANumberInRange_FormatsAsItsId() =>
        DescriptionItemId.For(3).ShouldNotBeNull().ToString().ShouldBe("D3");
}
