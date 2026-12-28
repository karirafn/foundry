using Foundry.Modules.Workers.Features.Roles;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Roles.WorkerRoleCatalogReaderTests;

public sealed class ParseLanguages
{
    private const string Manifest = """{"name":"demo","description":"Demo."}""";
    private const string Skill = "---\nname: demo-skill\ndescription: Does demo things.\n---\n\nBody.\n";

    private static Dictionary<string, string> RoleFiles()
    {
        Dictionary<string, string> files = new(StringComparer.Ordinal);

        foreach (string role in new[] { "implement", "triage", "review", "postmortem", "retrospective", "vetting" })
        {
            files[$"{role}/.claude-plugin/plugin.json"] = $$"""{"name":"{{role}}"}""";
            files[$"{role}/prompts/system.md"] = "You are {issueNumber} {issueContent}\n";
            files[$"{role}/prompts/task.md"] = "Task #{issueNumber}.\n";
        }

        files["retrospective/prompts/system.md"] = "Audit.\n";
        files["vetting/prompts/system.md"] = "Vet.\n";
        files["shared/.claude-plugin/plugin.json"] = Manifest;
        files["shared/prompts/principles.md"] = "Principles.\n";
        files["shared/prompts/principles/testing.md"] = "Testing:\n- A.\n";
        files["shared/prompts/principles/design.md"] = "Design:\n- A.\n";
        files["shared/prompts/principles/code.md"] = "Code:\n- A.\n";
        files["shared/prompts/principles/domain.md"] = "Domain:\n- A.\n";
        files["shared/prompts/decisions.md"] = "Decide.\n";
        return files;
    }

    private static Dictionary<string, string> LanguageFiles(string rule) => new(StringComparer.Ordinal)
    {
        ["demo/.claude-plugin/plugin.json"] = Manifest,
        ["demo/rules/demo-rule.md"] = rule,
        ["demo/skills/demo-skill/SKILL.md"] = Skill,
    };

    private static Result<WorkerRoleCatalogContent> ParseWith(Dictionary<string, string> languageFiles) =>
        WorkerRoleCatalogReader.Parse(RoleFiles(), languageFiles);

    private static string FailureMessage(Result<WorkerRoleCatalogContent> result)
    {
        Error error = result.ShouldBeOfType<Result<WorkerRoleCatalogContent>.Failure>().Error;
        error.Code.ShouldBe(WorkerRoleCatalogReader.InvalidCatalogCode);
        return error.Message;
    }

    [Fact]
    public void WhenThereIsNoLanguagesFolder_BothListsAreEmpty()
    {
        WorkerRoleCatalogContent catalog = WorkerRoleCatalogReader.Parse(RoleFiles())
            .ShouldBeOfType<Result<WorkerRoleCatalogContent>.Success>().Value;

        catalog.ShouldSatisfyAllConditions(
            () => catalog.LanguageRules.ShouldBeEmpty(),
            () => catalog.LanguageSkills.ShouldBeEmpty());
    }

    [Fact]
    public void WhenARuleAndASkillAreValid_ReadsThemWithTheirPredicates()
    {
        WorkerRoleCatalogContent catalog = ParseWith(LanguageFiles(
                "---\nextension: cs\nmin-tfm: 11\nknowledge-gap: demo since 2026-11\n---\n\nLoad the `demo-skill` skill.\n"))
            .ShouldBeOfType<Result<WorkerRoleCatalogContent>.Success>().Value;

        LanguageRuleEntry rule = catalog.LanguageRules.ShouldHaveSingleItem();
        LanguageSkillEntry skill = catalog.LanguageSkills.ShouldHaveSingleItem();
        rule.ShouldSatisfyAllConditions(
            () => rule.Name.ShouldBe("demo-rule"),
            () => rule.Language.ShouldBe("demo"),
            () => rule.Extension.ShouldBe("cs"),
            () => rule.MinTfm.ShouldBe(11),
            () => rule.KnowledgeGap.ShouldBe("demo since 2026-11"),
            () => rule.Path.ShouldBe("languages/demo/rules/demo-rule.md"),
            () => skill.Name.ShouldBe("demo-skill"),
            () => skill.Description.ShouldBe("Does demo things."),
            () => skill.Path.ShouldBe("languages/demo/skills/demo-skill/SKILL.md"));
    }

    [Fact]
    public void WhenAFolderHasRulesButNoSkills_IsValid()
    {
        Dictionary<string, string> files = LanguageFiles("---\nextension: cs\n---\n\nPlain rule.\n");
        files.Remove("demo/skills/demo-skill/SKILL.md");

        WorkerRoleCatalogContent catalog = ParseWith(files)
            .ShouldBeOfType<Result<WorkerRoleCatalogContent>.Success>().Value;

        catalog.ShouldSatisfyAllConditions(
            () => catalog.LanguageRules.Count.ShouldBe(1),
            () => catalog.LanguageSkills.ShouldBeEmpty());
    }

    [Fact]
    public void WhenAFolderHasSkillsButNoRules_IsValid()
    {
        Dictionary<string, string> files = LanguageFiles(string.Empty);
        files.Remove("demo/rules/demo-rule.md");

        WorkerRoleCatalogContent catalog = ParseWith(files)
            .ShouldBeOfType<Result<WorkerRoleCatalogContent>.Success>().Value;

        catalog.ShouldSatisfyAllConditions(
            () => catalog.LanguageRules.ShouldBeEmpty(),
            () => catalog.LanguageSkills.Count.ShouldBe(1));
    }

    [Fact]
    public void WhenARuleHasAnUnknownFrontmatterKey_FailsNamingTheFileAndKey()
    {
        string message = FailureMessage(ParseWith(LanguageFiles("---\nglob: x\n---\n\nBody.\n")));

        message.ShouldSatisfyAllConditions(
            () => message.ShouldContain("languages/demo/rules/demo-rule.md"),
            () => message.ShouldContain("'glob'"));
    }

    [Theory]
    [InlineData(".cs")]
    [InlineData("*.cs")]
    [InlineData("a/b")]
    [InlineData("")]
    public void WhenAnExtensionIsNotBare_FailsNamingTheFile(string extension)
    {
        string message = FailureMessage(ParseWith(LanguageFiles($"---\nextension: {extension}\n---\n\nBody.\n")));

        message.ShouldSatisfyAllConditions(
            () => message.ShouldContain("languages/demo/rules/demo-rule.md"),
            () => message.ShouldContain("extension"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("eleven")]
    [InlineData("11.0")]
    public void WhenMinTfmIsNotAPositiveInteger_FailsNamingTheFile(string minTfm)
    {
        string message = FailureMessage(ParseWith(LanguageFiles($"---\nmin-tfm: {minTfm}\n---\n\nBody.\n")));

        message.ShouldSatisfyAllConditions(
            () => message.ShouldContain("languages/demo/rules/demo-rule.md"),
            () => message.ShouldContain("min-tfm"));
    }

    [Theory]
    [InlineData("demo")]
    [InlineData("demo since 2026-13")]
    [InlineData("demo since 2026")]
    [InlineData("two words since 2026-11")]
    public void WhenKnowledgeGapIsMalformed_FailsNamingTheFile(string marker)
    {
        string message = FailureMessage(ParseWith(LanguageFiles($"---\nknowledge-gap: {marker}\n---\n\nBody.\n")));

        message.ShouldSatisfyAllConditions(
            () => message.ShouldContain("languages/demo/rules/demo-rule.md"),
            () => message.ShouldContain("knowledge-gap"));
    }

    [Fact]
    public void WhenARuleNamesASkillThatDoesNotExist_FailsNamingTheFileAndSkill()
    {
        string message = FailureMessage(ParseWith(LanguageFiles("---\nextension: cs\n---\n\nLoad the `missing` skill.\n")));

        message.ShouldBe(
            "'languages/demo/rules/demo-rule.md' names skill 'missing', which does not exist under 'languages/demo/skills/'.");
    }

    [Fact]
    public void WhenALanguageFolderHasNoManifest_FailsNamingTheFolder()
    {
        Dictionary<string, string> files = LanguageFiles("Body.\n");
        files.Remove("demo/.claude-plugin/plugin.json");

        string message = FailureMessage(ParseWith(files));

        message.ShouldContain("languages/demo/");
    }

    [Fact]
    public void WhenAManifestIsNotAJsonObject_FailsNamingTheFile()
    {
        Dictionary<string, string> files = LanguageFiles("Body.\n");
        files["demo/.claude-plugin/plugin.json"] = "[]";

        string message = FailureMessage(ParseWith(files));

        message.ShouldContain("languages/demo/.claude-plugin/plugin.json");
    }

    [Theory]
    [InlineData("---\ndescription: D.\n---\n", "name")]
    [InlineData("---\nname: demo-skill\n---\n", "description")]
    [InlineData("No frontmatter.\n", "name")]
    public void WhenASkillLacksNameOrDescription_FailsNamingTheFile(string skill, string key)
    {
        Dictionary<string, string> files = LanguageFiles("Body.\n");
        files["demo/skills/demo-skill/SKILL.md"] = skill;

        string message = FailureMessage(ParseWith(files));

        message.ShouldSatisfyAllConditions(
            () => message.ShouldContain("languages/demo/skills/demo-skill/SKILL.md"),
            () => message.ShouldContain($"'{key}'"));
    }
}
