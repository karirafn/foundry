using Foundry.Modules.Monitoring.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Domain.ValueObjects.RepositoryEligibilityTests;

public sealed class SameAs
{
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void WhenBothAreEligible_IsTheSameOnlyWhenThePlanLimitFlagsMatch(bool mine, bool theirs, bool expected)
    {
        // Arrange
        RepositoryEligibility eligibility = new RepositoryEligibility.Eligible(mine);

        // Act
        bool same = eligibility.SameAs(new RepositoryEligibility.Eligible(theirs));

        // Assert
        same.ShouldBe(expected);
    }
}
