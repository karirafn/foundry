using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.IssueTextTests;

public sealed class Create
{
    [Fact]
    public void WhenTheBodyIsAtTheCap_Accepts()
    {
        Result<IssueText> result = IssueText.Create("Title", new string('x', IssueText.MaxBodyLength));

        result.ShouldBeOfType<Result<IssueText>.Success>().Value.Body.Length.ShouldBe(20_000);
    }

    [Theory]
    [InlineData(257, 10)]
    [InlineData(10, 20_001)]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    public void WhenATextIsBlankOrOverItsCap_Rejects(int titleLength, int bodyLength)
    {
        Result<IssueText> result = IssueText.Create(new string('t', titleLength), new string('b', bodyLength));

        result.ShouldBeOfType<Result<IssueText>.Failure>().Error.Code.ShouldBe(IssueText.InvalidCode);
    }
}
