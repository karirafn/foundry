using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Verdicts.VerdictFrictionReaderTests;

public sealed class TryRead
{
    private static JsonNode? Json(string json) => JsonNode.Parse(json);

    [Fact]
    public void WhenTheArrayIsEmpty_ReadsNoItems()
    {
        // Act
        IReadOnlyList<FrictionItem>? friction = VerdictFrictionReader.TryRead(Json("[]"));

        // Assert
        friction.ShouldNotBeNull().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("missing_tool", FrictionCategory.MissingTool)]
    [InlineData("unclear_spec", FrictionCategory.UnclearSpec)]
    [InlineData("missing_context", FrictionCategory.MissingContext)]
    [InlineData("environment", FrictionCategory.Environment)]
    [InlineData("slow_feedback", FrictionCategory.SlowFeedback)]
    [InlineData("other", FrictionCategory.Other)]
    public void WhenAnItemNamesASchemaCategory_ReadsItsCategoryAndNote(string token, FrictionCategory expected)
    {
        // Act
        IReadOnlyList<FrictionItem>? friction =
            VerdictFrictionReader.TryRead(Json($$"""[{"category":"{{token}}","note":"Guessed the test command."}]"""));

        // Assert
        FrictionItem item = friction.ShouldNotBeNull().ShouldHaveSingleItem();
        item.ShouldSatisfyAllConditions(
            () => item.Category.ShouldBe(expected),
            () => item.Note.ShouldBe("Guessed the test command."));
    }

    [Fact]
    public void WhenThereAreThreeItems_ReadsThemInOrder()
    {
        // Act
        IReadOnlyList<FrictionItem>? friction = VerdictFrictionReader.TryRead(Json(
            """[{"category":"missing_tool","note":"a"},{"category":"environment","note":"b"},{"category":"other","note":"c"}]"""));

        // Assert
        friction.ShouldNotBeNull().Select(item => item.Note).ShouldBe(["a", "b", "c"]);
    }

    [Fact]
    public void WhenTheNoteIsAtTheMaximumLength_ReadsIt()
    {
        // Arrange
        string note = new('a', FrictionItem.NoteMaxLength);

        // Act
        IReadOnlyList<FrictionItem>? friction = VerdictFrictionReader.TryRead(Json($$"""[{"category":"other","note":"{{note}}"}]"""));

        // Assert
        friction.ShouldNotBeNull().ShouldHaveSingleItem().Note.ShouldBe(note);
    }

    [Theory]
    [InlineData("""{"category":"other","note":"a"}""")]
    [InlineData("""[{"category":"other","note":"a"},{"category":"other","note":"b"},{"category":"other","note":"c"},{"category":"other","note":"d"}]""")]
    [InlineData("""[{"category":"tooling","note":"a"}]""")]
    [InlineData("""[{"category":"other","note":""}]""")]
    [InlineData("""[{"category":"other"}]""")]
    [InlineData("""[{"note":"a"}]""")]
    [InlineData("""[{"category":"other","note":"a","severity":"high"}]""")]
    [InlineData("""[{"category":"other","note":3}]""")]
    [InlineData("""["other"]""")]
    public void WhenTheValueBreaksTheDefinition_ReturnsNull(string json)
    {
        // Act
        IReadOnlyList<FrictionItem>? friction = VerdictFrictionReader.TryRead(Json(json));

        // Assert
        friction.ShouldBeNull();
    }

    [Fact]
    public void WhenTheNoteIsOverTheMaximumLength_ReturnsNull()
    {
        // Arrange
        string note = new('a', FrictionItem.NoteMaxLength + 1);

        // Act
        IReadOnlyList<FrictionItem>? friction = VerdictFrictionReader.TryRead(Json($$"""[{"category":"other","note":"{{note}}"}]"""));

        // Assert
        friction.ShouldBeNull();
    }
}
