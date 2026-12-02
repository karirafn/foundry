using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.DismissalReasonTests;

public sealed class Create
{
    [Theory]
    [InlineData(1)]
    [InlineData(300)]
    public void WhenTheReasonIsWithinTheBounds_KeepsItTrimmed(int length)
    {
        string reason = new('r', length);

        Result<DismissalReason> result = DismissalReason.Create($"  {reason}  ");

        result.ShouldBeOfType<Result<DismissalReason>.Success>().Value.Text.Value.ShouldBe(reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void WhenTheReasonIsBlank_Rejects(string? reason)
    {
        Result<DismissalReason> result = DismissalReason.Create(reason);

        result.ShouldBeOfType<Result<DismissalReason>.Failure>().Error.Code.ShouldBe(DismissalReason.InvalidCode);
    }

    [Fact]
    public void WhenTheReasonIsOverTheCap_Rejects()
    {
        Result<DismissalReason> result = DismissalReason.Create(new string('r', 301));

        result.ShouldBeOfType<Result<DismissalReason>.Failure>().Error.Code.ShouldBe(DismissalReason.InvalidCode);
    }
}
