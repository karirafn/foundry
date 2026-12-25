using Foundry.Modules.Monitoring.Features.ReviewConflict;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.ReviewConflict.ReviewConflictPairTests;

public sealed class FromCheckKey
{
    [Fact]
    public void FromCheckKey_OfAPairsKey_ReturnsThatPair()
    {
        // Arrange
        ReviewConflictPair pair = ReviewConflictPair.Of("abc123", "def456");

        // Act
        ReviewConflictPair? parsed = ReviewConflictPair.FromCheckKey(pair.CheckKey);

        // Assert
        pair.CheckKey.ShouldBe("abc123:def456");
        parsed.ShouldBe(pair);
    }

    [Theory]
    [InlineData("abc123")]
    [InlineData("abc123:")]
    [InlineData(":def456")]
    [InlineData("a:b:c")]
    public void FromCheckKey_OfAnotherKey_ReturnsNull(string checkKey) =>
        ReviewConflictPair.FromCheckKey(checkKey).ShouldBeNull();

    [Theory]
    [InlineData(" ", "def456")]
    [InlineData("abc:123", "def456")]
    public void Of_ABlankHeadOrOneHoldingTheSeparator_Throws(string pullRequestHead, string defaultHead) =>
        Should.Throw<ArgumentException>(() => ReviewConflictPair.Of(pullRequestHead, defaultHead));
}
