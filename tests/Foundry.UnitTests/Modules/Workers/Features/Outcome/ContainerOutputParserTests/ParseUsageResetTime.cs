using Foundry.Modules.Credentials.Features.Usage;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.UnitTests.Modules.Monitoring.Features.Providers.Feedback;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.ContainerOutputParserTests;

public sealed class ParseUsageResetTime
{
    private static ContainerOutputParseResult ParseUsageLimitAt(string resultText, DateTimeOffset now)
    {
        ContainerOutputParser sut = new(
            NullLogger<ContainerOutputParser>.Instance,
            new PlanUsageWindowReader(),
            new FakeTimeProvider(now));

        string log = $$"""
            {"type":"result","subtype":"error","is_error":true,"api_error_status":429,"duration_ms":500,"num_turns":2,"result":"{{resultText}}","session_id":"xyz"}
            """;

        return sut.Parse(log);
    }

    [Theory]
    [InlineData("You've hit your weekly limit · resets Dec 20, 10am (UTC)")]
    [InlineData("You've hit your weekly limit · reset at Dec 20, 10am (UTC)")]
    [InlineData("You've hit your weekly limit · resets December 20, 10am (UTC)")]
    public void WhenDatedResetInUtc_ReturnsUsageLimitedAtThatDate(string resultText)
    {
        // Arrange
        DateTimeOffset now = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

        // Act
        ContainerOutputParseResult result = ParseUsageLimitAt(resultText, now);

        // Assert
        ContainerOutputParseResult.UsageLimited limited = result.ShouldBeOfType<ContainerOutputParseResult.UsageLimited>();
        limited.ResetsAt.ShouldBe(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void WhenDatedResetInIanaZone_ResolvesInThatZone()
    {
        // Arrange
        DateTimeOffset now = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

        // Act
        ContainerOutputParseResult result = ParseUsageLimitAt("resets Dec 20, 10am (America/New_York)", now);

        // Assert
        ContainerOutputParseResult.UsageLimited limited = result.ShouldBeOfType<ContainerOutputParseResult.UsageLimited>();
        limited.ResetsAt.ShouldBe(new DateTimeOffset(2026, 12, 20, 15, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void WhenDatedResetFallsInDstGap_AdvancesPastTheGap()
    {
        // Arrange — America/New_York springs forward on 2027-03-14, so 2:30am does not exist
        DateTimeOffset now = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);

        // Act
        ContainerOutputParseResult result = ParseUsageLimitAt("resets Mar 14, 2:30am (America/New_York)", now);

        // Assert
        ContainerOutputParseResult.UsageLimited limited = result.ShouldBeOfType<ContainerOutputParseResult.UsageLimited>();
        limited.ResetsAt.ShouldBe(new DateTimeOffset(2027, 3, 14, 7, 30, 0, TimeSpan.Zero));
    }

    [Fact]
    public void WhenDatedResetHasMinutes_HonoursThem()
    {
        // Arrange
        DateTimeOffset now = new(2027, 1, 1, 9, 0, 0, TimeSpan.Zero);

        // Act
        ContainerOutputParseResult result = ParseUsageLimitAt("resets Jan 3, 9:30pm (UTC)", now);

        // Assert
        ContainerOutputParseResult.UsageLimited limited = result.ShouldBeOfType<ContainerOutputParseResult.UsageLimited>();
        limited.ResetsAt.ShouldBe(new DateTimeOffset(2027, 1, 3, 21, 30, 0, TimeSpan.Zero));
    }

    [Fact]
    public void WhenDatedResetPassedMoreThanADayAgo_RollsToNextYear()
    {
        // Arrange
        DateTimeOffset now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

        // Act
        ContainerOutputParseResult result = ParseUsageLimitAt("resets Jan 1, 12am (UTC)", now);

        // Assert
        ContainerOutputParseResult.UsageLimited limited = result.ShouldBeOfType<ContainerOutputParseResult.UsageLimited>();
        limited.ResetsAt.ShouldBe(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void WhenDatedResetIsEarlierToday_KeepsThatInstant()
    {
        // Arrange
        DateTimeOffset now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

        // Act
        ContainerOutputParseResult result = ParseUsageLimitAt("resets Dec 20, 10am (UTC)", now);

        // Assert
        ContainerOutputParseResult.UsageLimited limited = result.ShouldBeOfType<ContainerOutputParseResult.UsageLimited>();
        limited.ResetsAt.ShouldBe(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void WhenDatedResetIsNotARealDate_ReturnsCreditsExhausted()
    {
        // Arrange
        DateTimeOffset now = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

        // Act
        ContainerOutputParseResult result = ParseUsageLimitAt("resets Feb 30, 10am (UTC)", now);

        // Assert
        result.ShouldBeOfType<ContainerOutputParseResult.CreditsExhausted>();
    }

    [Fact]
    public void WhenBareTimeResetIsLaterToday_ResolvesToTodayAtThatTime()
    {
        // Arrange
        DateTimeOffset now = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

        // Act
        ContainerOutputParseResult result = ParseUsageLimitAt("resets 3pm (UTC)", now);

        // Assert
        ContainerOutputParseResult.UsageLimited limited = result.ShouldBeOfType<ContainerOutputParseResult.UsageLimited>();
        limited.ResetsAt.ShouldBe(new DateTimeOffset(2026, 12, 18, 15, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void WhenBareTimeResetHasPassedToday_ResolvesToTomorrowAtThatTime()
    {
        // Arrange
        DateTimeOffset now = new(2026, 12, 18, 16, 0, 0, TimeSpan.Zero);

        // Act
        ContainerOutputParseResult result = ParseUsageLimitAt("resets 3pm (UTC)", now);

        // Assert
        ContainerOutputParseResult.UsageLimited limited = result.ShouldBeOfType<ContainerOutputParseResult.UsageLimited>();
        limited.ResetsAt.ShouldBe(new DateTimeOffset(2026, 12, 19, 15, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void WhenBareTimeResetInIanaZoneHasPassed_ResolvesToTomorrowInThatZone()
    {
        // Arrange — 10am in New York (15:00Z) has passed at 20:00Z on Dec 18
        DateTimeOffset now = new(2026, 12, 18, 20, 0, 0, TimeSpan.Zero);

        // Act
        ContainerOutputParseResult result = ParseUsageLimitAt("resets 10am (America/New_York)", now);

        // Assert
        ContainerOutputParseResult.UsageLimited limited = result.ShouldBeOfType<ContainerOutputParseResult.UsageLimited>();
        limited.ResetsAt.ShouldBe(new DateTimeOffset(2026, 12, 19, 15, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void WhenDatedResetIsMoreThanAMonthAway_ReturnsCreditsExhausted()
    {
        // Arrange — Dec 20 read on Jan 10 resolves to the next Dec 20, about 11 months ahead
        DateTimeOffset now = new(2027, 1, 10, 9, 0, 0, TimeSpan.Zero);

        // Act
        ContainerOutputParseResult result = ParseUsageLimitAt("resets Dec 20, 10am (UTC)", now);

        // Assert
        result.ShouldBeOfType<ContainerOutputParseResult.CreditsExhausted>();
    }

    [Fact]
    public void WhenIsoResetIsMoreThanAMonthAway_ReturnsCreditsExhausted()
    {
        // Arrange
        DateTimeOffset now = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);
        string resetText = $"resets at {now.AddDays(60):yyyy-MM-ddTHH:mm:ssZ}";

        // Act
        ContainerOutputParseResult result = ParseUsageLimitAt(resetText, now);

        // Assert
        result.ShouldBeOfType<ContainerOutputParseResult.CreditsExhausted>();
    }

    [Fact]
    public void WhenIsoResetIsAWeekAway_ReturnsUsageLimited()
    {
        // Arrange
        DateTimeOffset now = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);
        DateTimeOffset expected = now.AddDays(6);
        string resetText = $"resets at {expected:yyyy-MM-ddTHH:mm:ssZ}";

        // Act
        ContainerOutputParseResult result = ParseUsageLimitAt(resetText, now);

        // Assert
        ContainerOutputParseResult.UsageLimited limited = result.ShouldBeOfType<ContainerOutputParseResult.UsageLimited>();
        limited.ResetsAt.ShouldBe(expected);
    }

    [Theory]
    [InlineData("resets Dec \u0662\u0660, 10am (UTC)")]
    [InlineData("resets Dec 20, \u0661\u0660am (UTC)")]
    [InlineData("resets Dec 20, 10:\u0663\u0660am (UTC)")]
    [InlineData("resets Dec 20, \uFF11\uFF10am (UTC)")]
    public void WhenResetDigitsAreNotAscii_ReturnsCreditsExhausted(string resultText)
    {
        // Arrange
        DateTimeOffset now = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

        // Act
        ContainerOutputParseResult result = ParseUsageLimitAt(resultText, now);

        // Assert
        result.ShouldBeOfType<ContainerOutputParseResult.CreditsExhausted>();
    }
}
