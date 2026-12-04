using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.ImplementedWithdrawalTests;

public sealed class Parse
{
    [Theory]
    [InlineData(1)]
    [InlineData(200)]
    public void WhenTheNoteIsWithinTheBounds_KeepsItTrimmedInTheReason(int length)
    {
        // Arrange
        string note = new('n', length);

        // Act
        Result<Withdrawal.Implemented> result = Withdrawal.Implemented.Parse($"  {note}  ");

        // Assert
        result.ShouldBeOfType<Result<Withdrawal.Implemented>.Success>().Value.Reason.ShouldBe($"implemented: {note}");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void WhenTheNoteIsBlank_Rejects(string? note)
    {
        // Act
        Result<Withdrawal.Implemented> result = Withdrawal.Implemented.Parse(note);

        // Assert
        result.ShouldBeOfType<Result<Withdrawal.Implemented>.Failure>().Error.Code.ShouldBe(Withdrawal.Implemented.InvalidCode);
    }

    [Fact]
    public void WhenTheNoteIsOverTheCap_Rejects()
    {
        // Act
        Result<Withdrawal.Implemented> result = Withdrawal.Implemented.Parse(new string('n', 201));

        // Assert
        result.ShouldBeOfType<Result<Withdrawal.Implemented>.Failure>().Error.Code.ShouldBe(Withdrawal.Implemented.InvalidCode);
    }
}
