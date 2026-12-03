using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Outcome;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.LanguageRulesLineParserTests;

public sealed class Parse
{
    // The format workers/entrypoint.sh prints (report_language_rules): fields in this order, comma-separated lists.
    private const string Line = "FOUNDRY_LANGUAGE_RULES loaded=csharp-unions,zeta skills=csharp-unions failed=odd";

    [Fact]
    public void WhenTheLogHoldsOneWellFormedLine_ReturnsItsThreeLists()
    {
        // Act
        LanguageLoads? loads = LanguageRulesLineParser.Parse($"noise\n{Line}\nmore noise\n");

        // Assert
        loads.ShouldNotBeNull();
        loads.Loaded.ShouldBe(["csharp-unions", "zeta"]);
        loads.Skills.ShouldBe(["csharp-unions"]);
        loads.Failed.ShouldBe(["odd"]);
    }

    [Fact]
    public void WhenEveryListIsEmpty_ReturnsEmptyListsNotUnknown()
    {
        // Act
        LanguageLoads? loads = LanguageRulesLineParser.Parse("FOUNDRY_LANGUAGE_RULES loaded= skills= failed=\n");

        // Assert
        loads.ShouldNotBeNull();
        loads.Loaded.ShouldBeEmpty();
        loads.Skills.ShouldBeEmpty();
        loads.Failed.ShouldBeEmpty();
    }

    [Fact]
    public void WhenTheLineCarriesADockerTimestamp_ReadsPastIt()
    {
        // Act
        LanguageLoads? loads = LanguageRulesLineParser.Parse($"2026-12-03T14:00:00.123456789Z {Line}\r\n");

        // Assert
        loads.ShouldNotBeNull().Loaded.ShouldBe(["csharp-unions", "zeta"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Worker role: implement\n{\"type\":\"result\",\"is_error\":false}\n")]
    public void WhenThereIsNoLine_ReturnsNull(string? log)
    {
        LanguageRulesLineParser.Parse(log).ShouldBeNull();
    }

    [Fact]
    public void WhenTheLineIsQuotedMidLine_ReturnsNull()
    {
        LanguageRulesLineParser.Parse($"echo {Line}\n").ShouldBeNull();
    }

    [Fact]
    public void WhenTheLineAppearsTwice_ReturnsNull()
    {
        LanguageRulesLineParser.Parse($"{Line}\n{Line}\n").ShouldBeNull();
    }

    [Theory]
    [InlineData("FOUNDRY_LANGUAGE_RULES loaded=a skills=b")]
    [InlineData("FOUNDRY_LANGUAGE_RULES skills=b loaded=a failed=c")]
    [InlineData("FOUNDRY_LANGUAGE_RULES loaded=a  skills=b failed=c")]
    [InlineData("FOUNDRY_LANGUAGE_RULES loaded=a skills=b failed=c extra")]
    [InlineData("FOUNDRY_LANGUAGE_RULES loaded=a,,b skills= failed=")]
    [InlineData("FOUNDRY_LANGUAGE_RULES loaded=a, skills= failed=")]
    [InlineData("FOUNDRY_LANGUAGE_RULES loaded= skills=-leading-dash failed=")]
    [InlineData("FOUNDRY_LANGUAGE_RULES loaded= skills= failed=a/b")]
    [InlineData("FOUNDRY_LANGUAGE_RULES loaded=a.b skills= failed=")]
    public void WhenTheLineIsMalformed_ReturnsNull(string line)
    {
        LanguageRulesLineParser.Parse(line + "\n").ShouldBeNull();
    }
}
