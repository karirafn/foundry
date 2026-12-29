using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects;

public sealed class CriterionIdTests
{
    [Theory]
    [InlineData("AC1", 1)]
    [InlineData("AC9", 9)]
    [InlineData("AC10", 10)]
    [InlineData("AC39", 39)]
    [InlineData("AC40", 40)]
    public void TryParse_AnIdInRange_ReadsItsNumber(string text, int number) =>
        CriterionId.TryParse(text).ShouldNotBeNull().Number.ShouldBe(number);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("AC")]
    [InlineData("AC0")]
    [InlineData("AC01")]
    [InlineData("AC41")]
    [InlineData("AC100")]
    [InlineData("ac1")]
    [InlineData("D1")]
    [InlineData(" AC1")]
    [InlineData("AC1 ")]
    [InlineData("AC-1")]
    [InlineData("AC１")]
    public void TryParse_AnythingElse_ReturnsNull(string? text) =>
        CriterionId.TryParse(text).ShouldBeNull();

    [Theory]
    [InlineData(0)]
    [InlineData(41)]
    public void For_ANumberOutOfRange_ReturnsNull(int number) =>
        CriterionId.For(number).ShouldBeNull();

    [Fact]
    public void For_ANumberInRange_FormatsAsItsId() =>
        CriterionId.For(12).ShouldNotBeNull().ToString().ShouldBe("AC12");
}
