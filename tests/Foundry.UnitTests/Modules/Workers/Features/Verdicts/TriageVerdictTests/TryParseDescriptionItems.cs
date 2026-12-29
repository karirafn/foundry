using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.Verdicts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Verdicts.TriageVerdictTests;

public sealed class TryParseDescriptionItems
{
    private const string Question =
        """{"question":"Which endpoint?","problem":"Two are configured.","impact":"Migrations target the wrong one.","options":["SQLite","Postgres"],"recommendation":{"option":"b","reason":"Production runs it."},"evidence":["src/Db.cs:12 opens SQLite"]}""";

    private const string ReadyPrefix =
        """{"friction":[],"outcome":"ready","kind":"feature","demand":"routine","demandReason":"none","screenshots":"none","screenshotsReason":"none",""";

    private static JsonObject Json(string json) => JsonNode.Parse(json)!.AsObject();

    private static JsonObject Ready(JsonNode? descriptionItems)
    {
        JsonObject output = Json(ReadyPrefix + """ "decisions":[]}""");

        if (descriptionItems is not null)
        {
            output["descriptionItems"] = descriptionItems;
        }

        return output;
    }

    private static JsonArray Items(params string[] items) => new([.. items.Select(item => (JsonNode?)JsonValue.Create(item))]);

    [Fact]
    public void WhenAReadyVerdictListsItems_ParsesThemInOrder()
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready(Items("The commands run and their outcome (AC 8).", "The post-merge steps under Notes.")));

        // Assert
        verdict.ShouldBeOfType<TriageVerdict.Ready>().DescriptionItems
            .ShouldBe(["The commands run and their outcome (AC 8).", "The post-merge steps under Notes."]);
    }

    [Fact]
    public void WhenAReadyVerdictListsNoItems_ParsesAnEmptyList()
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready(descriptionItems: null));

        // Assert
        verdict.ShouldBeOfType<TriageVerdict.Ready>().DescriptionItems.ShouldBeEmpty();
    }

    [Fact]
    public void WhenAReadyVerdictListsAnEmptyArray_ParsesAnEmptyList()
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready(new JsonArray()));

        // Assert
        verdict.ShouldBeOfType<TriageVerdict.Ready>().DescriptionItems.ShouldBeEmpty();
    }

    [Fact]
    public void WhenAReadyVerdictListsExactlyTheMaximumItems_ParsesThem()
    {
        // Arrange
        string[] items = [.. Enumerable.Range(1, TriageResult.Ready.MaxDescriptionItems).Select(i => $"Item {i}.")];

        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready(Items(items)));

        // Assert
        verdict.ShouldBeOfType<TriageVerdict.Ready>().DescriptionItems.ShouldBe(items);
    }

    [Fact]
    public void WhenAReadyVerdictListsMoreThanTheMaximumItems_ReturnsNull()
    {
        // Arrange
        string[] items = [.. Enumerable.Range(1, TriageResult.Ready.MaxDescriptionItems + 1).Select(i => $"Item {i}.")];

        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready(Items(items)));

        // Assert
        verdict.ShouldBeNull();
    }

    [Fact]
    public void WhenAnItemIsExactlyTheMaximumLength_ParsesIt()
    {
        // Arrange
        string item = new('a', TriageResult.Ready.DescriptionItemMaxLength);

        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready(Items(item)));

        // Assert
        verdict.ShouldBeOfType<TriageVerdict.Ready>().DescriptionItems.ShouldBe([item]);
    }

    [Fact]
    public void WhenAnItemIsOverTheMaximumLength_ReturnsNull()
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready(Items(new string('a', TriageResult.Ready.DescriptionItemMaxLength + 1))));

        // Assert
        verdict.ShouldBeNull();
    }

    [Theory]
    [InlineData("The commands\nrun.")]
    [InlineData("The commands\rrun.")]
    [InlineData("")]
    [InlineData("   ")]
    public void WhenAnItemIsNotOneNonBlankLine_ReturnsNull(string item)
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Ready(Items("The post-merge steps.", item)));

        // Assert
        verdict.ShouldBeNull();
    }

    [Theory]
    [InlineData(ReadyPrefix + """ "descriptionItems":"The post-merge steps."}""")]
    [InlineData(ReadyPrefix + """ "descriptionItems":null}""")]
    [InlineData(ReadyPrefix + """ "descriptionItems":[1]}""")]
    [InlineData(ReadyPrefix + """ "descriptionItems":[null]}""")]
    [InlineData(ReadyPrefix + """ "descriptionItems":[{"text":"The post-merge steps."}]}""")]
    public void WhenTheItemsAreNotAnArrayOfStrings_ReturnsNull(string json)
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Json(json));

        // Assert
        verdict.ShouldBeNull();
    }

    [Theory]
    [InlineData($$"""{"friction":[],"outcome":"needs_input","kind":"feature","questions":[{{Question}}],"descriptionItems":["The post-merge steps."]}""")]
    [InlineData($$"""{"friction":[],"outcome":"needs_input","kind":"feature","questions":[{{Question}}],"descriptionItems":[]}""")]
    [InlineData("""{"friction":[],"outcome":"blocked","kind":"feature","blockedBy":[{"issue":15,"reason":"Needs the schema."}],"descriptionItems":["The post-merge steps."]}""")]
    [InlineData("""{"friction":[],"outcome":"blocked","kind":"feature","blockedBy":[{"issue":15,"reason":"Needs the schema."}],"descriptionItems":[]}""")]
    public void WhenANeedsInputOrBlockedVerdictCarriesItems_ReturnsNull(string json)
    {
        // Act
        TriageVerdict? verdict = TriageVerdict.TryParse(Json(json));

        // Assert
        verdict.ShouldBeNull();
    }

    [Fact]
    public void WhenTwoReadyVerdictsDifferOnlyInItemOrder_TheyAreNotEqual()
    {
        // Arrange
        TriageVerdict? first = TriageVerdict.TryParse(Ready(Items("One.", "Two.")));

        // Act
        bool equal = first == TriageVerdict.TryParse(Ready(Items("Two.", "One.")));

        // Assert
        equal.ShouldBeFalse();
    }
}
