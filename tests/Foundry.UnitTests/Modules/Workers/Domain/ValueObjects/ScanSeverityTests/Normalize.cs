using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.ScanSeverityTests;

public sealed class Normalize
{
    // The levels `dotnet list package --vulnerable --format json` prints as `severity`.
    [Theory]
    [InlineData("Low", ScanSeverity.Low)]
    [InlineData("Moderate", ScanSeverity.Moderate)]
    [InlineData("High", ScanSeverity.High)]
    [InlineData("Critical", ScanSeverity.Critical)]
    public void WhenTheSeverityIsALevel_ReturnsThatLevel(string raw, ScanSeverity expected)
    {
        // Act / Assert
        ScanSeverityNormalization.Normalize(raw).ShouldBe(expected);
    }

    // The levels `npm audit --json` prints as a via advisory's `severity`.
    [Theory]
    [InlineData("low", ScanSeverity.Low)]
    [InlineData("moderate", ScanSeverity.Moderate)]
    [InlineData("high", ScanSeverity.High)]
    [InlineData("critical", ScanSeverity.Critical)]
    public void WhenTheSeverityIsAnNpmLevel_ReturnsThatLevel(string raw, ScanSeverity expected)
    {
        // Act / Assert
        ScanSeverityNormalization.Normalize(raw).ShouldBe(expected);
    }

    [Theory]
    [InlineData("info")]
    [InlineData("INFO")]
    public void WhenTheSeverityIsInfo_ReturnsLow(string raw)
    {
        // Act / Assert
        ScanSeverityNormalization.Normalize(raw).ShouldBe(ScanSeverity.Low);
    }

    [Theory]
    [InlineData("low", ScanSeverity.Low)]
    [InlineData("CRITICAL", ScanSeverity.Critical)]
    [InlineData("mOdErAtE", ScanSeverity.Moderate)]
    public void WhenTheCaseDiffers_MatchesCaseInsensitively(string raw, ScanSeverity expected)
    {
        // Act / Assert
        ScanSeverityNormalization.Normalize(raw).ShouldBe(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("severe")]
    [InlineData("none")]
    [InlineData(null)]
    public void WhenTheSeverityIsUnrecognised_ReturnsUnknown(string? raw)
    {
        // Act / Assert
        ScanSeverityNormalization.Normalize(raw).ShouldBe(ScanSeverity.Unknown);
    }
}
