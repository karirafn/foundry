using Foundry.UnitTests.Modules.Workers.Features.Roles.PromptSentenceLengthTests;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Roles.PostmortemPromptTests;

public sealed class PostmortemPrompts
{
    private const int MaxWords = 20;

    private static readonly string PromptsDirectory =
        Path.Combine(RepositoryRoot.WorkersDirectory, "roles", "postmortem", "prompts");

    [Theory]
    [InlineData("system.md")]
    [InlineData("task.md")]
    public void EverySentence_HasAtMost20Words(string file)
    {
        // Arrange
        string text = File.ReadAllText(Path.Combine(PromptsDirectory, file));

        // Act
        List<string> offenders = [.. PromptSentences.Split(text)
            .Where(sentence => sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > MaxWords)];

        // Assert
        offenders.ShouldBeEmpty();
    }

    [Fact]
    public void TheSystemPrompt_SaysNoSuggestionIsAGoodResult()
    {
        // Act
        string text = File.ReadAllText(Path.Combine(PromptsDirectory, "system.md"));

        // Assert
        text.ShouldContain("Returning no suggestion is a good result.");
    }

    [Fact]
    public void TheSystemPrompt_AsksForASightingWhenAListedSuggestionNamesTheCause()
    {
        // Act
        string text = File.ReadAllText(Path.Combine(PromptsDirectory, "system.md"));

        // Assert
        text.ShouldSatisfyAllConditions(
            () => text.ShouldContain("When a listed suggestion names the cause you found, return a `sighting` of it instead of a suggestion."),
            () => text.ShouldContain("Propose one new suggestion only when no listed suggestion names the cause."));
    }
}
