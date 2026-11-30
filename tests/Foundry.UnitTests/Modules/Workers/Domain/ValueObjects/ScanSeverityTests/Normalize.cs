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
    [InlineData("info")]
    [InlineData(null)]
    public void WhenTheSeverityIsUnrecognised_ReturnsUnknown(string? raw)
    {
        // Act / Assert
        ScanSeverityNormalization.Normalize(raw).ShouldBe(ScanSeverity.Unknown);
    }
}
