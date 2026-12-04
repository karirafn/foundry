using System.Text.Json;
using System.Text.RegularExpressions;

using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Roles;

/// <summary>A Language Rule read from <c>workers/languages/&lt;language&gt;/rules/&lt;name&gt;.md</c>.</summary>
/// <param name="Name">The rule file stem.</param>
/// <param name="Language">The language folder name.</param>
/// <param name="Extension">The bare file extension the rule applies to, when it declares one.</param>
/// <param name="MinTfm">The lowest target framework major version the rule applies to, when it declares one.</param>
/// <param name="KnowledgeGap">The <c>&lt;name&gt; since &lt;yyyy-mm&gt;</c> marker of a Knowledge-Gap Block, when it has one.</param>
/// <param name="Path">The file path relative to the build context.</param>
/// <param name="Content">The normalized file text.</param>
internal sealed record LanguageRuleEntry(
    string Name,
    string Language,
    string? Extension,
    int? MinTfm,
    string? KnowledgeGap,
    string Path,
    string Content);

/// <summary>A Language Skill read from <c>workers/languages/&lt;language&gt;/skills/&lt;name&gt;/SKILL.md</c>.</summary>
internal sealed record LanguageSkillEntry(
    string Name,
    string Language,
    string Description,
    string Path,
    string Content);

/// <summary>Reads and validates the Language Rules and Language Skills of the worker build context.</summary>
internal static partial class LanguageGuidanceReader
{
    /// <summary>The languages folder, relative to the <c>workers/</c> build context.</summary>
    internal const string LanguagesFolder = "languages";

    private const string RulesFolder = "rules/";
    private const string SkillsFolder = "skills/";
    private const string SkillFileName = "SKILL.md";

    private static readonly string[] AllowedKeys = ["extension", "min-tfm", "knowledge-gap"];

    internal static Result<(IReadOnlyList<LanguageRuleEntry> Rules, IReadOnlyList<LanguageSkillEntry> Skills)> Read(
        IReadOnlyDictionary<string, string> files)
    {
        List<LanguageRuleEntry> rules = [];
        List<LanguageSkillEntry> skills = [];

        string[] languages =
        [
            .. files.Keys
                .Where(path => path.Contains('/', StringComparison.Ordinal))
                .Select(path => path[..path.IndexOf('/', StringComparison.Ordinal)])
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];

        foreach (string language in languages)
        {
            string manifestPath = $"{language}/{WorkerRoleCatalogReader.PluginManifestPath}";

            if (ManifestError(files, manifestPath, language) is { } manifestError)
            {
                return Invalid(manifestError);
            }

            string prefix = language + "/";
            List<LanguageSkillEntry> languageSkills = [];

            foreach ((string path, string raw) in files.OrderBy(file => file.Key, StringComparer.Ordinal))
            {
                if (!path.StartsWith(prefix, StringComparison.Ordinal)
                    || path[prefix.Length..].StartsWith(SkillsFolder, StringComparison.Ordinal) is false)
                {
                    continue;
                }

                string[] parts = path[(prefix.Length + SkillsFolder.Length)..].Split('/');

                if (parts is not [_, SkillFileName])
                {
                    continue;
                }

                string full = $"{LanguagesFolder}/{path}";
                string content = Normalize(raw);
                IReadOnlyDictionary<string, string> frontmatter = WorkerRoleCatalogReader.ReadFrontmatter(content);

                if (!frontmatter.TryGetValue("name", out string? name) || name.Length == 0)
                {
                    return Invalid($"'{full}' has no 'name' in its frontmatter.");
                }

                if (!frontmatter.TryGetValue("description", out string? description) || description.Length == 0)
                {
                    return Invalid($"'{full}' has no 'description' in its frontmatter.");
                }

                languageSkills.Add(new LanguageSkillEntry(name, language, description, full, content));
            }

            skills.AddRange(languageSkills);

            foreach ((string path, string raw) in files.OrderBy(file => file.Key, StringComparer.Ordinal))
            {
                string rulesPrefix = prefix + RulesFolder;

                if (!path.StartsWith(rulesPrefix, StringComparison.Ordinal)
                    || path[rulesPrefix.Length..].Contains('/', StringComparison.Ordinal)
                    || !path.EndsWith(".md", StringComparison.Ordinal))
                {
                    continue;
                }

                Result<LanguageRuleEntry> rule = ReadRule(language, path, raw, languageSkills);

                if (rule is not Result<LanguageRuleEntry>.Success success)
                {
                    return Result<(IReadOnlyList<LanguageRuleEntry>, IReadOnlyList<LanguageSkillEntry>)>.Fail(
                        ((Result<LanguageRuleEntry>.Failure)rule).Error);
                }

                rules.Add(success.Value);
            }
        }

        return Result<(IReadOnlyList<LanguageRuleEntry>, IReadOnlyList<LanguageSkillEntry>)>.Ok((rules, skills));
    }

    private static Result<LanguageRuleEntry> ReadRule(
        string language,
        string path,
        string raw,
        List<LanguageSkillEntry> languageSkills)
    {
        string full = $"{LanguagesFolder}/{path}";
        string content = Normalize(raw);
        IReadOnlyDictionary<string, string> frontmatter = WorkerRoleCatalogReader.ReadFrontmatter(content);

        foreach (string key in frontmatter.Keys)
        {
            if (!AllowedKeys.Contains(key, StringComparer.Ordinal))
            {
                return Fail($"'{full}' has the frontmatter key '{key}'; only extension, min-tfm and knowledge-gap are allowed.");
            }
        }

        frontmatter.TryGetValue("extension", out string? extension);
        frontmatter.TryGetValue("min-tfm", out string? minTfm);
        frontmatter.TryGetValue("knowledge-gap", out string? knowledgeGap);

        if (extension is not null && !ExtensionPattern().IsMatch(extension))
        {
            return Fail($"'{full}' has the extension '{extension}'; it must be a bare extension of letters and digits, with no dot, glob or slash.");
        }

        if (minTfm is not null && !MinTfmPattern().IsMatch(minTfm))
        {
            return Fail($"'{full}' has the min-tfm '{minTfm}'; it must be a positive integer.");
        }

        if (knowledgeGap is not null && !KnowledgeGapPattern().IsMatch(knowledgeGap))
        {
            return Fail($"'{full}' has the knowledge-gap '{knowledgeGap}'; it must read '<name> since <yyyy-mm>'.");
        }

        foreach (Match match in NamedSkillPattern().Matches(content))
        {
            string skill = match.Groups[1].Value;

            if (!languageSkills.Any(candidate => candidate.Name == skill))
            {
                return Fail($"'{full}' names skill '{skill}', which does not exist under '{LanguagesFolder}/{language}/skills/'.");
            }
        }

        return Result<LanguageRuleEntry>.Ok(new LanguageRuleEntry(
            System.IO.Path.GetFileNameWithoutExtension(path),
            language,
            extension,
            minTfm is null ? null : int.Parse(minTfm, System.Globalization.CultureInfo.InvariantCulture),
            knowledgeGap,
            full,
            content));
    }

    private static string? ManifestError(IReadOnlyDictionary<string, string> files, string manifestPath, string language)
    {
        string full = $"{LanguagesFolder}/{manifestPath}";

        if (!files.TryGetValue(manifestPath, out string? manifest))
        {
            return $"'{LanguagesFolder}/{language}/' has no plugin manifest ({WorkerRoleCatalogReader.PluginManifestPath}).";
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(manifest);

            return document.RootElement.ValueKind == JsonValueKind.Object ? null : $"'{full}' is not a JSON object.";
        }
        catch (JsonException)
        {
            return $"'{full}' is not valid JSON.";
        }
    }

    private static string Normalize(string content) =>
        content.Replace("\r\n", "\n", StringComparison.Ordinal).TrimStart('\uFEFF');

    private static Result<LanguageRuleEntry> Fail(string message) =>
        Result<LanguageRuleEntry>.Fail(new Error(WorkerRoleCatalogReader.InvalidCatalogCode, message));

    private static Result<(IReadOnlyList<LanguageRuleEntry>, IReadOnlyList<LanguageSkillEntry>)> Invalid(string message) =>
        Result<(IReadOnlyList<LanguageRuleEntry>, IReadOnlyList<LanguageSkillEntry>)>.Fail(
            new Error(WorkerRoleCatalogReader.InvalidCatalogCode, message));

    [GeneratedRegex("^[A-Za-z0-9]+$")]
    private static partial Regex ExtensionPattern();

    [GeneratedRegex("^[1-9][0-9]*$")]
    private static partial Regex MinTfmPattern();

    [GeneratedRegex(@"^\S+ since \d{4}-(0[1-9]|1[0-2])$")]
    private static partial Regex KnowledgeGapPattern();

    [GeneratedRegex(@"`([^`]+)`\s+skill\b")]
    private static partial Regex NamedSkillPattern();
}
