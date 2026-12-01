using System.Text.RegularExpressions;

using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Roles.PromptSentenceLengthTests;

/// <summary>Caps every sentence of Foundry-written prompt text at <see cref="MaxWords"/> words.</summary>
public sealed partial class PromptSentenceLength
{
    private const int MaxWords = 30;

    private static readonly string RolesDirectory =
        Path.Combine(RepositoryRoot.WorkersDirectory, WorkerRoleCatalogReader.RolesFolder);

    public static TheoryData<string, string[]> SplitCases => new()
    {
        { "Intro.\n\n```\nOne. Two. Three.\n```\n\nOutro.", ["Intro.", "Outro."] },
        { "Use `a. b` here. Then stop.", ["Use `a. b` here.", "Then stop."] },
        { "Edit system.md now. Version 1.0 ships.", ["Edit system.md now.", "Version 1.0 ships."] },
        { "Use tools, e.g. grep, i.e. search. Done.", ["Use tools, e.g. grep, i.e. search.", "Done."] },
        { "- First item.\n- Second item.\n1. Third item.", ["- First item.", "- Second item.", "1. Third item."] },
        { "- One. Two.\n  Three? Four!", ["- One.", "Two.", "Three?", "Four!"] },
        { "A wrapped\nparagraph line.\n\nNext.", ["A wrapped paragraph line.", "Next."] },
        { "Ask J. Smith first; then go: now.", ["Ask J. Smith first; then go: now."] },
    };

    [Theory]
    [MemberData(nameof(SplitCases))]
    public void Split_SeparatesSentencesWithoutFalseBoundaries(string text, string[] expected)
    {
        // Act
        IReadOnlyList<string> sentences = PromptSentences.Split(text);

        // Assert
        sentences.ShouldBe(expected);
    }

    [Fact]
    public void Offenders_ASentenceOf31Words_IsReportedWithItsSource()
    {
        // Arrange
        string sentence = string.Join(' ', Enumerable.Repeat("word", 31)) + ".";

        // Act
        IReadOnlyList<string> offenders = Offenders("review/prompts/system.md", "Short one. " + sentence);

        // Assert
        string offender = offenders.ShouldHaveSingleItem();
        offender.ShouldContain("review/prompts/system.md");
        offender.ShouldContain(sentence);
    }

    [Fact]
    public void Offenders_ASentenceOf30Words_Passes()
    {
        // Arrange
        string sentence = string.Join(' ', Enumerable.Repeat("word", 30)) + ".";

        // Act
        IReadOnlyList<string> offenders = Offenders("x.md", sentence);

        // Assert
        offenders.ShouldBeEmpty();
    }

    [Fact]
    public void RoleFiles_HaveNoSentenceOverTheCap()
    {
        // Arrange
        List<string> offenders = [];
        foreach (string file in Directory.EnumerateFiles(RolesDirectory, "*.md", SearchOption.AllDirectories)
                     .Where(file => !string.Equals(Path.GetFileName(file), "README.md", StringComparison.OrdinalIgnoreCase))
                     .Order(StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(RolesDirectory, file).Replace('\\', '/');
            offenders.AddRange(Offenders(relative, File.ReadAllText(file)));
        }

        // Assert
        offenders.ShouldBeEmpty(string.Join('\n', offenders));
    }

    [Fact]
    public void SystemPromptBuilderText_HasNoSentenceOverTheCap()
    {
        // Arrange
        List<(string Source, string Text)> texts =
        [
            ("restricted-safety-preamble", SystemPromptBuilder.RestrictedSafetyPreamble),
            .. SystemPromptBuilder.DescribeSections(timeoutMinutes: 120).Select(section => (section.Key, section.Content)),
        ];

        // Act
        List<string> offenders = [.. texts.SelectMany(text => Offenders(text.Source, text.Text))];

        // Assert
        offenders.ShouldBeEmpty(string.Join('\n', offenders));
    }

    private static List<string> Offenders(string source, string text) =>
    [
        .. PromptSentences.Split(Placeholder().Replace(text, string.Empty))
            .Where(sentence => PromptSentences.WordCount(sentence) > MaxWords)
            .Select(sentence => $"{source}: ({PromptSentences.WordCount(sentence)} words) {sentence}"),
    ];

    [GeneratedRegex(@"\{[A-Za-z][A-Za-z0-9]*\}", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Placeholder();
}
