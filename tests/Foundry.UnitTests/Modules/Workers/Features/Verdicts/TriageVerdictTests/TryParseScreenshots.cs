using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.Verdicts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Verdicts.TriageVerdictTests;

public sealed class TryParseScreenshots
{
    private const string Question =
        """{"question":"Which endpoint?","problem":"Two are configured.","impact":"Migrations target the wrong one.","options":["SQLite","Postgres"],"recommendation":{"option":"b","reason":"Production runs it."},"evidence":["src/Db.cs:12 opens SQLite"]}""";

    private static JsonObject Json(string json) => JsonNode.Parse(json)!.AsObject();

    private static JsonObject Ready(JsonNode? screenshots, JsonNode? screenshotsReason)
    {
        JsonObject output = new()
        {
            ["outcome"] = "ready",
            ["kind"] = "feature",
            ["friction"] = new JsonArray(),
            ["demand"] = "routine",
            ["demandReason"] = "none",
        };

        if (screenshots is not null)
        {
            output["screenshots"] = screenshots;
        }

        if (screenshotsReason is not null)
        {
            output["screenshotsReason"] = screenshotsReason;
        }

        return output;
    }

    [Fact]
    public void WhenAReadyVerdictRequiresScreenshotsWithAReason_ParsesTheRequirementAndReason()
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready("required", "Adds a settings dialog."));

        // Assert
        TriageVerdict.Ready ready = verdict.ShouldBeOfType<TriageVerdict.Ready>();
        ready.ShouldSatisfyAllConditions(
            () => ready.Screenshots.ShouldBe(ScreenshotRequirement.Required),
            () => ready.ScreenshotsReason.ShouldBe("Adds a settings dialog."));
    }

    [Fact]
    public void WhenAReadyVerdictOwesNoScreenshotsWithAReason_ParsesTheRequirementAndReason()
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready("none", "desktop UI, cannot render"));

        // Assert
        TriageVerdict.Ready ready = verdict.ShouldBeOfType<TriageVerdict.Ready>();
        ready.ShouldSatisfyAllConditions(
            () => ready.Screenshots.ShouldBe(ScreenshotRequirement.None),
            () => ready.ScreenshotsReason.ShouldBe("desktop UI, cannot render"));
    }

    [Fact]
    public void WhenTheReasonIsExactlyTheMaximumLength_ParsesIt()
    {
        // Arrange
        string reason = new('a', TriageResult.Ready.ScreenshotsReasonMaxLength);

        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready("required", reason));

        // Assert
        verdict.ShouldBeOfType<TriageVerdict.Ready>().ScreenshotsReason.ShouldBe(reason);
    }

    [Fact]
    public void WhenTheReasonIsOverTheMaximumLength_ReturnsNull()
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready("required", new string('a', TriageResult.Ready.ScreenshotsReasonMaxLength + 1)));

        // Assert
        verdict.ShouldBeNull();
    }

    [Fact]
    public void WhenAReadyVerdictHasNoScreenshots_ReturnsNull()
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready(screenshots: null, screenshotsReason: "none"));

        // Assert
        verdict.ShouldBeNull();
    }

    [Fact]
    public void WhenAReadyVerdictHasNoScreenshotsReason_ReturnsNull()
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready("none", screenshotsReason: null));

        // Assert
        verdict.ShouldBeNull();
    }

    [Theory]
    [InlineData("Required")]
    [InlineData("optional")]
    [InlineData("yes")]
    public void WhenTheScreenshotsTokenIsUnknown_ReturnsNull(string token)
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready(token, "none"));

        // Assert
        verdict.ShouldBeNull();
    }

    [Theory]
    [InlineData("""{"friction":[],"outcome":"ready","kind":"feature","demand":"routine","demandReason":"none","screenshots":1,"screenshotsReason":"none"}""")]
    [InlineData("""{"friction":[],"outcome":"ready","kind":"feature","demand":"routine","demandReason":"none","screenshots":null,"screenshotsReason":"none"}""")]
    [InlineData("""{"friction":[],"outcome":"ready","kind":"feature","demand":"routine","demandReason":"none","screenshots":["none"],"screenshotsReason":"none"}""")]
    public void WhenTheScreenshotsValueIsNotAString_ReturnsNull(string json)
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Json(json));

        // Assert
        verdict.ShouldBeNull();
    }

    [Theory]
    [InlineData("Adds a\ndialog.")]
    [InlineData("Adds a\rdialog.")]
    [InlineData("")]
    [InlineData("   ")]
    public void WhenTheReasonIsNotOneNonBlankLine_ReturnsNull(string reason)
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready("required", reason));

        // Assert
        verdict.ShouldBeNull();
    }

    [Theory]
    [InlineData("""{"friction":[],"outcome":"ready","kind":"feature","demand":"routine","demandReason":"none","screenshots":"none","screenshotsReason":7}""")]
    [InlineData("""{"friction":[],"outcome":"ready","kind":"feature","demand":"routine","demandReason":"none","screenshots":"none","screenshotsReason":null}""")]
    public void WhenTheReasonIsNotAString_ReturnsNull(string json)
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Json(json));

        // Assert
        verdict.ShouldBeNull();
    }

    [Theory]
    [InlineData($$"""{"friction":[],"outcome":"needs_input","kind":"feature","questions":[{{Question}}],"screenshots":"none"}""")]
    [InlineData($$"""{"friction":[],"outcome":"needs_input","kind":"feature","questions":[{{Question}}],"screenshotsReason":"none"}""")]
    [InlineData($$"""{"friction":[],"outcome":"needs_input","kind":"feature","questions":[{{Question}}],"screenshots":"none","screenshotsReason":"none"}""")]
    public void WhenANeedsInputVerdictCarriesScreenshotsOrReason_ReturnsNull(string json)
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Json(json));

        // Assert
        verdict.ShouldBeNull();
    }

    [Theory]
    [InlineData("""{"friction":[],"outcome":"blocked","kind":"feature","blockedBy":[{"issue":15,"reason":"Needs the schema."}],"screenshots":"required"}""")]
    [InlineData("""{"friction":[],"outcome":"blocked","kind":"feature","blockedBy":[{"issue":15,"reason":"Needs the schema."}],"screenshotsReason":"none"}""")]
    [InlineData("""{"friction":[],"outcome":"blocked","kind":"feature","blockedBy":[{"issue":15,"reason":"Needs the schema."}],"screenshots":"none","screenshotsReason":"none"}""")]
    public void WhenABlockedVerdictCarriesScreenshotsOrReason_ReturnsNull(string json)
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Json(json));

        // Assert
        verdict.ShouldBeNull();
    }
}
