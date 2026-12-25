using Foundry.Modules.Workers.Features.Outcome;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.UsageResetTimeParserTests;

public sealed class TryParse
{
    [Fact]
    public void WhenDatedResetIsFeb29InANonLeapYear_ResolvesToTheNextYearsFeb29()
    {
        // Arrange — 2027 has no Feb 29, and 2028 does
        DateTimeOffset now = new(2027, 12, 18, 9, 0, 0, TimeSpan.Zero);

        // Act
        DateTimeOffset? result = UsageResetTimeParser.TryParse("resets Feb 29, 10am (UTC)", now);

        // Assert
        result.ShouldBe(new DateTimeOffset(2028, 2, 29, 10, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void WhenDatedResetIsFeb29AndNoUpcomingYearHasIt_ReturnsNull()
    {
        // Arrange — neither 2026 nor 2027 has a Feb 29
        DateTimeOffset now = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

        // Act
        DateTimeOffset? result = UsageResetTimeParser.TryParse("resets Feb 29, 10am (UTC)", now);

        // Assert
        result.ShouldBeNull();
    }
}
