using System.Text.Json;
using System.Text.Json.Nodes;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Modules.Workers.Features.Verdicts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Roles.RepositoryRolesTests;

/// <summary>
/// Guards the role folders checked into <c>workers/roles/</c> against the roles and placeholders defined in code
/// (ADR 0095): a role without a folder, or a prompt using a placeholder Foundry does not fill, fails here rather than
/// at image build or dispatch.
/// </summary>
public sealed class RepositoryRoles
{
    private static readonly string RolesDirectory =
        Path.Combine(RepositoryRoot.WorkersDirectory, WorkerRoleCatalogReader.RolesFolder);

    private static readonly string[] ForbiddenTopLevelKeywords = ["allOf", "anyOf", "oneOf"];

    private const string SingleLinePattern = @"^[^\r\n]+$";

    public static TheoryData<string> RoleNames => [.. WorkerRole.All.Select(role => role.Name)];

    [Theory]
    [MemberData(nameof(RoleNames))]
    public void EveryRoleDefinedInCode_HasAPluginManifestAndPromptsInTheRepository(string roleName)
    {
        // Arrange
        string roleDirectory = Path.Combine(RolesDirectory, roleName);

        // Assert
        roleDirectory.ShouldSatisfyAllConditions(
            () => File.Exists(Path.Combine(roleDirectory, WorkerRoleCatalogReader.PluginManifestPath)).ShouldBeTrue(),
            () => File.Exists(Path.Combine(roleDirectory, WorkerRoleCatalogReader.SystemPromptPath)).ShouldBeTrue(),
            () => File.Exists(Path.Combine(roleDirectory, WorkerRoleCatalogReader.TaskPromptPath)).ShouldBeTrue());
    }

    [Fact]
    public void TheSharedPluginLoadedForEveryRole_ExistsInTheRepository()
    {
        // Assert
        File.Exists(Path.Combine(RolesDirectory, WorkerRole.SharedFolder, WorkerRoleCatalogReader.PluginManifestPath))
            .ShouldBeTrue();
    }

    [Theory]
    [MemberData(nameof(RoleNames))]
    public void RoleSystemPrompt_UsesOnlyPlaceholdersFoundryFills(string roleName)
    {
        // Arrange
        string template = File.ReadAllText(Path.Combine(RolesDirectory, roleName, WorkerRoleCatalogReader.SystemPromptPath));

        // Act
        IReadOnlyList<string> placeholders = RolePromptPlaceholders.FindIn(template);

        // Assert
        placeholders.ShouldAllBe(placeholder => RolePromptPlaceholders.SystemPrompt.Contains(placeholder));
    }

    [Theory]
    [MemberData(nameof(RoleNames))]
    public void RoleTaskPrompt_UsesOnlyPlaceholdersFoundryFillsAndRequiresTheIssueNumberWhenItHasAnIssue(string roleName)
    {
        // Arrange
        string template = File.ReadAllText(Path.Combine(RolesDirectory, roleName, WorkerRoleCatalogReader.TaskPromptPath));

        // Act
        IReadOnlyList<string> placeholders = RolePromptPlaceholders.FindIn(template);

        // Assert
        placeholders.ShouldSatisfyAllConditions(
            () => placeholders.ShouldAllBe(placeholder => RolePromptPlaceholders.TaskPrompt.Contains(placeholder)),
            () => placeholders.Contains(RolePromptPlaceholders.IssueNumber)
                .ShouldBe(WorkerRole.FromStored(roleName).SubjectKind != RunSubjectKind.None));
    }

    [Fact]
    public void TheRepositoryRoleCatalog_Loads()
    {
        // Act
        Result<WorkerRoleCatalogContent> result = WorkerRoleCatalogReader.ReadFromDirectory(RepositoryRoot.WorkersDirectory);

        // Assert
        WorkerRoleCatalogContent catalog = result.ShouldBeOfType<Result<WorkerRoleCatalogContent>.Success>().Value;
        catalog.Roles.Select(role => role.Role).ShouldBe(WorkerRole.All);
    }

    [Fact]
    public void TheRepositoryCatalog_HoldsTheCsharpUnionsRuleAndSkill()
    {
        // Act
        WorkerRoleCatalogContent catalog = LoadRepositoryCatalog();

        // Assert
        catalog.ShouldSatisfyAllConditions(
            () => catalog.LanguageRules.ShouldContain(rule => rule.Name == "csharp-unions" && rule.Language == "csharp"),
            () => catalog.LanguageSkills.ShouldContain(skill => skill.Name == "csharp-unions" && skill.Language == "csharp"));
    }

    [Fact]
    public void TheImplementRole_HasAVerdictSchema()
    {
        // Act
        WorkerRoleCatalogContent catalog = LoadRepositoryCatalog();

        // Assert
        catalog.Find(WorkerRole.Implement).ShouldNotBeNull().VerdictSchema.ShouldNotBeNull();
    }

    [Fact]
    public void NoRoleVerdictSchema_HasATopLevelAllOfAnyOfOrOneOf()
    {
        // Arrange
        WorkerRoleCatalogContent catalog = LoadRepositoryCatalog();

        // Act
        string[] offenders =
        [
            .. catalog.Roles.SelectMany(role => ForbiddenTopLevelKeywordsIn(role)),
        ];

        // Assert
        offenders.ShouldBeEmpty();
    }

    [Fact]
    public void TheImplementVerdictSchema_MatchesTheTypedImplementVerdict()
    {
        // Arrange
        JsonObject schema = ReadJsonObject(Path.Combine(RolesDirectory, WorkerRole.Implement.Name, WorkerRoleCatalogReader.VerdictSchemaPath));

        // Act
        string[] outcomes = [.. schema["properties"]![ImplementVerdict.OutcomeProperty]!["enum"]!.AsArray().Select(node => node!.GetValue<string>())];
        string[] required = [.. schema["required"]!.AsArray().Select(node => node!.GetValue<string>())];
        string? conditionalOutcome = schema["if"]?["properties"]?[ImplementVerdict.OutcomeProperty]?["const"]?.GetValue<string>();
        string[] requiredWhenConditional = [.. schema["then"]!["required"]!.AsArray().Select(node => node!.GetValue<string>())];
        string[] requiredOtherwise = [.. schema["else"]!["required"]!.AsArray().Select(node => node!.GetValue<string>())];
        string[] properties = [.. schema["properties"]!.AsObject().Select(pair => pair.Key)];

        // Assert
        schema.ShouldSatisfyAllConditions(
            () => outcomes.ShouldBe([ImplementVerdict.DoneToken, ImplementVerdict.NeedsInputToken]),
            () => required.ShouldBe([ImplementVerdict.OutcomeProperty, VerdictFrictionReader.FrictionProperty], ignoreOrder: true),
            () => properties.ShouldBe(
                [
                    ImplementVerdict.OutcomeProperty,
                    ImplementVerdict.QuestionsProperty,
                    ImplementVerdict.PullRequestProperty,
                    VerdictFrictionReader.FrictionProperty,
                ],
                ignoreOrder: true),
            () => conditionalOutcome.ShouldBe(ImplementVerdict.NeedsInputToken),
            () => requiredWhenConditional.ShouldBe([ImplementVerdict.QuestionsProperty]),
            () => requiredOtherwise.ShouldBe([ImplementVerdict.PullRequestProperty]),
            () => schema["properties"]![ImplementVerdict.QuestionsProperty]!["$ref"]!.GetValue<string>().ShouldBe("#/$defs/questions"),
            () => schema["additionalProperties"]!.GetValue<bool>().ShouldBeFalse());
    }

    [Fact]
    public void TheImplementVerdictPullRequestSchema_MatchesTheTypedPullRequest()
    {
        // Arrange
        JsonObject schema = ReadJsonObject(Path.Combine(RolesDirectory, WorkerRole.Implement.Name, WorkerRoleCatalogReader.VerdictSchemaPath));

        // Act
        JsonNode pullRequest = schema["properties"]![ImplementVerdict.PullRequestProperty]!;
        JsonNode Property(string name) => pullRequest["properties"]![name]!;
        string[] required = [.. pullRequest["required"]!.AsArray().Select(node => node!.GetValue<string>())];
        string[] properties = [.. pullRequest["properties"]!.AsObject().Select(pair => pair.Key)];

        // Assert
        pullRequest.ShouldSatisfyAllConditions(
            () => pullRequest["type"]!.GetValue<string>().ShouldBe("object"),
            () => pullRequest["additionalProperties"]!.GetValue<bool>().ShouldBeFalse(),
            () => required.ShouldBe(
                [ImplementVerdict.SummaryProperty, ImplementVerdict.ChangesProperty, ImplementVerdict.VerificationProperty],
                ignoreOrder: true),
            () => properties.ShouldBe(
                [
                    ImplementVerdict.SummaryProperty,
                    ImplementVerdict.ChangesProperty,
                    ImplementVerdict.VerificationProperty,
                    ImplementVerdict.CauseProperty,
                    ImplementVerdict.AttentionProperty,
                    ImplementVerdict.NotesProperty,
                    ImplementVerdict.ScreenshotsProperty,
                    ImplementVerdict.ScreenshotsSkippedProperty,
                    ImplementVerdict.DescriptionItemsProperty,
                    ImplementVerdict.CriterionTestsProperty,
                ],
                ignoreOrder: true),
            () => AssertString(Property(ImplementVerdict.SummaryProperty), PullRequestSummary.MaxLength, singleLine: true),
            () => AssertLines(Property(ImplementVerdict.ChangesProperty), 1, PullRequestDescription.MaxChanges, PullRequestDescription.ItemMaxLength),
            () => AssertLines(
                Property(ImplementVerdict.VerificationProperty), 1, PullRequestDescription.MaxVerification, PullRequestDescription.ItemMaxLength),
            () => AssertLines(
                Property(ImplementVerdict.AttentionProperty), 0, PullRequestDescription.MaxAttention, PullRequestDescription.AttentionItemMaxLength),
            () => AssertString(Property(ImplementVerdict.CauseProperty), PullRequestDescription.CauseMaxLength, singleLine: false),
            () => AssertString(Property(ImplementVerdict.NotesProperty), PullRequestDescription.NotesMaxLength, singleLine: false),
            () => AssertString(
                Property(ImplementVerdict.ScreenshotsSkippedProperty), PullRequestDescription.ScreenshotsSkippedMaxLength, singleLine: true));
    }

    [Fact]
    public void TheImplementVerdictScreenshotsSchema_MatchesTheTypedListedScreenshot()
    {
        // Arrange
        JsonObject schema = ReadJsonObject(Path.Combine(RolesDirectory, WorkerRole.Implement.Name, WorkerRoleCatalogReader.VerdictSchemaPath));

        // Act
        JsonNode screenshots = schema["properties"]![ImplementVerdict.PullRequestProperty]!["properties"]![ImplementVerdict.ScreenshotsProperty]!;
        JsonNode item = screenshots["items"]!;
        JsonNode file = item["properties"]![ImplementVerdict.ScreenshotFileProperty]!;
        string[] required = [.. item["required"]!.AsArray().Select(node => node!.GetValue<string>())];
        string[] properties = [.. item["properties"]!.AsObject().Select(pair => pair.Key)];

        // Assert
        screenshots.ShouldSatisfyAllConditions(
            () => screenshots["type"]!.GetValue<string>().ShouldBe("array"),
            () => screenshots["minItems"]!.GetValue<int>().ShouldBe(0),
            () => screenshots["maxItems"]!.GetValue<int>().ShouldBe(ListedScreenshot.MaxCount),
            () => item["type"]!.GetValue<string>().ShouldBe("object"),
            () => item["additionalProperties"]!.GetValue<bool>().ShouldBeFalse(),
            () => required.ShouldBe([ImplementVerdict.ScreenshotFileProperty, ImplementVerdict.ScreenshotCaptionProperty], ignoreOrder: true),
            () => properties.ShouldBe([ImplementVerdict.ScreenshotFileProperty, ImplementVerdict.ScreenshotCaptionProperty], ignoreOrder: true),
            () => file["type"]!.GetValue<string>().ShouldBe("string"),
            () => file["pattern"]!.GetValue<string>().ShouldBe("^[a-z0-9][a-z0-9-]{0,62}\\.png$"),
            () => AssertString(item["properties"]![ImplementVerdict.ScreenshotCaptionProperty]!, ScreenshotCaption.MaxLength, singleLine: true));
    }

    [Fact]
    public void TheImplementVerdictDescriptionItemsSchema_MatchesTheTypedAnswer()
    {
        // Arrange
        JsonObject schema = ReadJsonObject(Path.Combine(RolesDirectory, WorkerRole.Implement.Name, WorkerRoleCatalogReader.VerdictSchemaPath));

        // Act
        JsonNode items = schema["properties"]![ImplementVerdict.PullRequestProperty]!["properties"]![ImplementVerdict.DescriptionItemsProperty]!;
        JsonNode item = items["items"]!;
        JsonNode id = item["properties"]![ImplementVerdict.DescriptionItemIdProperty]!;
        string[] required = [.. item["required"]!.AsArray().Select(node => node!.GetValue<string>())];
        string[] properties = [.. item["properties"]!.AsObject().Select(pair => pair.Key)];

        // Assert
        items.ShouldSatisfyAllConditions(
            () => items["type"]!.GetValue<string>().ShouldBe("array"),
            () => items["minItems"]!.GetValue<int>().ShouldBe(0),
            () => items["maxItems"]!.GetValue<int>().ShouldBe(PullRequestDescription.MaxDescriptionItems),
            () => item["type"]!.GetValue<string>().ShouldBe("object"),
            () => item["additionalProperties"]!.GetValue<bool>().ShouldBeFalse(),
            () => required.ShouldBe([ImplementVerdict.DescriptionItemIdProperty, ImplementVerdict.DescriptionItemTextProperty], ignoreOrder: true),
            () => properties.ShouldBe([ImplementVerdict.DescriptionItemIdProperty, ImplementVerdict.DescriptionItemTextProperty], ignoreOrder: true),
            () => id["type"]!.GetValue<string>().ShouldBe("string"),
            () => id["pattern"]!.GetValue<string>().ShouldBe("^D[1-8]$"),
            () => AssertString(
                item["properties"]![ImplementVerdict.DescriptionItemTextProperty]!, PullRequestDescription.DescriptionItemMaxLength, singleLine: false));
    }

    [Fact]
    public void TheImplementVerdictCriterionTestsSchema_MatchesTheTypedAnswer()
    {
        // Arrange
        JsonObject schema = ReadJsonObject(Path.Combine(RolesDirectory, WorkerRole.Implement.Name, WorkerRoleCatalogReader.VerdictSchemaPath));

        // Act
        JsonNode entries = schema["properties"]![ImplementVerdict.PullRequestProperty]!["properties"]![ImplementVerdict.CriterionTestsProperty]!;
        JsonNode entry = entries["items"]!;
        JsonNode id = entry["properties"]![ImplementVerdict.CriterionIdProperty]!;
        JsonNode tests = entry["properties"]![ImplementVerdict.CriterionTestListProperty]!;
        JsonNode test = tests["items"]!;
        string[] required = [.. entry["required"]!.AsArray().Select(node => node!.GetValue<string>())];
        string[] properties = [.. entry["properties"]!.AsObject().Select(pair => pair.Key)];
        string[] testRequired = [.. test["required"]!.AsArray().Select(node => node!.GetValue<string>())];
        string[] testProperties = [.. test["properties"]!.AsObject().Select(pair => pair.Key)];

        // Assert
        entries.ShouldSatisfyAllConditions(
            () => entries["type"]!.GetValue<string>().ShouldBe("array"),
            () => entries["minItems"]!.GetValue<int>().ShouldBe(0),
            () => entries["maxItems"]!.GetValue<int>().ShouldBe(PullRequestDescription.MaxCriterionTests),
            () => entry["type"]!.GetValue<string>().ShouldBe("object"),
            () => entry["additionalProperties"]!.GetValue<bool>().ShouldBeFalse(),
            () => required.ShouldBe([ImplementVerdict.CriterionIdProperty]),
            () => properties.ShouldBe(
                [ImplementVerdict.CriterionIdProperty, ImplementVerdict.CriterionTestListProperty, ImplementVerdict.CriterionNoTestProperty],
                ignoreOrder: true),
            () => id["type"]!.GetValue<string>().ShouldBe("string"),
            () => id["pattern"]!.GetValue<string>().ShouldBe("^AC([1-9]|[1-3][0-9]|40)$"),
            () => tests["type"]!.GetValue<string>().ShouldBe("array"),
            () => tests["minItems"]!.GetValue<int>().ShouldBe(0),
            () => tests["maxItems"]!.GetValue<int>().ShouldBe(PullRequestDescription.MaxTestsPerCriterion),
            () => test["type"]!.GetValue<string>().ShouldBe("object"),
            () => test["additionalProperties"]!.GetValue<bool>().ShouldBeFalse(),
            () => testRequired.ShouldBe([ImplementVerdict.TestFileProperty, ImplementVerdict.TestNameProperty], ignoreOrder: true),
            () => testProperties.ShouldBe([ImplementVerdict.TestFileProperty, ImplementVerdict.TestNameProperty], ignoreOrder: true),
            () => AssertString(test["properties"]![ImplementVerdict.TestFileProperty]!, PullRequestDescription.TestFileMaxLength, singleLine: true),
            () => AssertString(test["properties"]![ImplementVerdict.TestNameProperty]!, PullRequestDescription.TestNameMaxLength, singleLine: true),
            () => AssertString(
                entry["properties"]![ImplementVerdict.CriterionNoTestProperty]!, PullRequestDescription.NoTestMaxLength, singleLine: true));
    }

    private static void AssertString(JsonNode property, int maxLength, bool singleLine)
    {
        property["type"]!.GetValue<string>().ShouldBe("string");
        property["minLength"]!.GetValue<int>().ShouldBe(1);
        property["maxLength"]!.GetValue<int>().ShouldBe(maxLength);
        (property["pattern"]?.GetValue<string>()).ShouldBe(singleLine ? @"^[^\r\n]+$" : null);
    }

    private static void AssertLines(JsonNode property, int minItems, int maxItems, int itemMaxLength)
    {
        property["type"]!.GetValue<string>().ShouldBe("array");
        property["minItems"]!.GetValue<int>().ShouldBe(minItems);
        property["maxItems"]!.GetValue<int>().ShouldBe(maxItems);
        AssertString(property["items"]!, itemMaxLength, singleLine: true);
    }

    [Fact]
    public void TheSharedQuestionsDefinition_MatchesTheQuestionsReader()
    {
        // Arrange
        JsonObject definitions = ReadJsonObject(
            Path.Combine(RolesDirectory, WorkerRole.SharedFolder, WorkerRoleCatalogReader.SharedVerdictDefinitionsPath));

        // Act
        JsonNode questions = definitions["$defs"]!["questions"]!;
        JsonNode items = questions["items"]!;
        string[] itemRequired = [.. items["required"]!.AsArray().Select(node => node!.GetValue<string>())];

        // Assert
        questions.ShouldSatisfyAllConditions(
            () => questions["type"]!.GetValue<string>().ShouldBe("array"),
            () => questions["minItems"]!.GetValue<int>().ShouldBe(1),
            () => items["additionalProperties"]!.GetValue<bool>().ShouldBeFalse(),
            () => itemRequired.ShouldBe([
                VerdictQuestionsReader.QuestionProperty,
                VerdictQuestionsReader.ProblemProperty,
                VerdictQuestionsReader.ImpactProperty,
                VerdictQuestionsReader.OptionsProperty,
                VerdictQuestionsReader.RecommendationProperty,
                VerdictQuestionsReader.EvidenceProperty]),
            () => items["properties"]![VerdictQuestionsReader.OptionsProperty]!["minItems"]!.GetValue<int>().ShouldBe(InputQuestion.Structured.MinOptions),
            () => items["properties"]![VerdictQuestionsReader.OptionsProperty]!["maxItems"]!.GetValue<int>().ShouldBe(InputQuestion.Structured.MaxOptions),
            () => items["properties"]![VerdictQuestionsReader.EvidenceProperty]!["maxItems"]!.GetValue<int>().ShouldBe(InputQuestion.Structured.MaxEvidence),
            () => items["properties"]![VerdictQuestionsReader.RecommendationProperty]!["required"]!.AsArray()
                .Select(node => node!.GetValue<string>())
                .ShouldBe([VerdictQuestionsReader.RecommendedOptionProperty, VerdictQuestionsReader.ReasonProperty]),
            () => items["properties"]![VerdictQuestionsReader.RecommendationProperty]!["properties"]![VerdictQuestionsReader.RecommendedOptionProperty]!["enum"]!.AsArray()
                .Select(node => node!.GetValue<string>())
                .ShouldBe(Enumerable.Range(0, InputQuestion.Structured.MaxOptions).Select(InputQuestion.Structured.LetterOf)));
    }

    [Fact]
    public void TheSharedFrictionDefinition_MatchesTheFrictionReader()
    {
        // Arrange
        JsonObject definitions = ReadJsonObject(
            Path.Combine(RolesDirectory, WorkerRole.SharedFolder, WorkerRoleCatalogReader.SharedVerdictDefinitionsPath));

        // Act
        JsonNode friction = definitions["$defs"]![VerdictFrictionReader.FrictionProperty]!;
        JsonNode items = friction["items"]!;
        JsonNode note = items["properties"]![VerdictFrictionReader.NoteProperty]!;

        // Assert
        friction.ShouldSatisfyAllConditions(
            () => friction["type"]!.GetValue<string>().ShouldBe("array"),
            () => friction["minItems"]!.GetValue<int>().ShouldBe(0),
            () => friction["maxItems"]!.GetValue<int>().ShouldBe(FrictionItem.MaxItems),
            () => items["additionalProperties"]!.GetValue<bool>().ShouldBeFalse(),
            () => StringsOf(items["required"]).ShouldBe(
                [VerdictFrictionReader.CategoryProperty, VerdictFrictionReader.NoteProperty], ignoreOrder: true),
            () => StringsOf(items["properties"]![VerdictFrictionReader.CategoryProperty]!["enum"])
                .ShouldBe(FrictionCategoryTokens.All),
            () => note["type"]!.GetValue<string>().ShouldBe("string"),
            () => note["minLength"]!.GetValue<int>().ShouldBe(1),
            () => note["maxLength"]!.GetValue<int>().ShouldBe(FrictionItem.NoteMaxLength));
    }

    public static TheoryData<string> RolesReportingFriction => ["triage", "implement", "review"];

    [Theory]
    [MemberData(nameof(RolesReportingFriction))]
    public void EveryRoleVerdictSchema_RequiresTheSharedFrictionDefinition(string roleName)
    {
        // Arrange
        JsonObject schema = ReadJsonObject(Path.Combine(RolesDirectory, roleName, WorkerRoleCatalogReader.VerdictSchemaPath));

        // Assert
        schema.ShouldSatisfyAllConditions(
            () => StringsOf(schema["required"]).ShouldContain(VerdictFrictionReader.FrictionProperty),
            () => schema["properties"]![VerdictFrictionReader.FrictionProperty]!["$ref"]!.GetValue<string>()
                .ShouldBe("#/$defs/friction"),
            () => (schema["$defs"] as JsonObject)?.ContainsKey(VerdictFrictionReader.FrictionProperty).ShouldNotBe(true));
    }

    [Theory]
    [MemberData(nameof(RolesReportingFriction))]
    public void RoleSystemPrompt_AsksOnceForFriction(string roleName)
    {
        // Arrange
        const string instruction =
            "Report friction that slowed you, such as a missing tool or an unclear spec. Use an empty list when there was none.";

        // Act
        string prompt = ReadSystemPrompt(roleName);
        int occurrences = prompt.Split('\n').Count(line => line == instruction);

        // Assert
        occurrences.ShouldBe(1);
    }

    [Theory]
    [MemberData(nameof(RoleNames))]
    public void EveryRoleVerdictSchemaReference_ResolvesToASharedOrOwnDefinition(string roleName)
    {
        // Arrange
        string schemaPath = Path.Combine(RolesDirectory, roleName, WorkerRoleCatalogReader.VerdictSchemaPath);

        if (!File.Exists(schemaPath))
        {
            return;
        }

        JsonObject schema = ReadJsonObject(schemaPath);
        JsonObject shared = ReadJsonObject(
            Path.Combine(RolesDirectory, WorkerRole.SharedFolder, WorkerRoleCatalogReader.SharedVerdictDefinitionsPath));
        HashSet<string> definitions = [
            .. (schema["$defs"] as JsonObject ?? []).Select(pair => pair.Key),
            .. (shared["$defs"] as JsonObject ?? []).Select(pair => pair.Key)];

        // Act
        List<string> references = [];
        CollectReferences(schema, references);
        const string DefsPrefix = "#/$defs/";
        string[] unresolved = [.. references.Where(reference =>
            !reference.StartsWith(DefsPrefix, StringComparison.Ordinal)
            || !definitions.Contains(reference[DefsPrefix.Length..]))];

        // Assert
        unresolved.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("""{"friction":[],"outcome":"done","pullRequest":{"summary":"add retry to webhook delivery","changes":["Adds retry."],"verification":["dotnet test: passed."]}}""", RunVerdictStatus.Done)]
    [InlineData("""{"friction":[],"outcome":"done"}""", RunVerdictStatus.Invalid)]
    [InlineData("""{"friction":[],"outcome":"needs_input","questions":[{"question":"Which database?","problem":"Two are configured.","impact":"Migrations target the wrong one.","options":["SQLite","Postgres"],"recommendation":{"option":"b","reason":"Production runs it."},"evidence":["src/Db.cs:12 opens SQLite"]}]}""", RunVerdictStatus.NeedsInput)]
    public void ASampleMatchingTheImplementVerdictSchema_ParsesWithTheImplementVerdictParser(string sample, RunVerdictStatus expected)
    {
        // Act
        RunVerdict verdict = new ImplementVerdictParser().Parse(JsonNode.Parse(sample)!.AsObject());

        // Assert
        verdict.Status.ShouldBe(expected);
    }

    [Fact]
    public void TheTriageRole_HasAVerdictSchema()
    {
        // Act
        WorkerRoleCatalogContent catalog = LoadRepositoryCatalog();

        // Assert
        catalog.Find(WorkerRole.Triage).ShouldNotBeNull().VerdictSchema.ShouldNotBeNull();
    }

    [Fact]
    public void TheTriageVerdictSchema_MatchesTheTypedTriageVerdict()
    {
        // Arrange
        JsonObject schema = ReadJsonObject(Path.Combine(RolesDirectory, WorkerRole.Triage.Name, WorkerRoleCatalogReader.VerdictSchemaPath));

        // Act
        string[] outcomes = [.. schema["properties"]![TriageVerdict.OutcomeProperty]!["enum"]!.AsArray().Select(node => node!.GetValue<string>())];
        string[] kinds = [.. schema["properties"]![TriageVerdict.KindProperty]!["enum"]!.AsArray().Select(node => node!.GetValue<string>())];
        string[] required = [.. schema["required"]!.AsArray().Select(node => node!.GetValue<string>())];
        string? conditionalOutcome = schema["if"]?["properties"]?[TriageVerdict.OutcomeProperty]?["const"]?.GetValue<string>();
        string[] conditionallyRequired = [.. schema["then"]!["required"]!.AsArray().Select(node => node!.GetValue<string>())];
        JsonNode blockedBy = schema["properties"]![TriageVerdict.BlockedByProperty]!;
        JsonNode blockerProperties = blockedBy["items"]!["properties"]!;

        // Assert
        schema.ShouldSatisfyAllConditions(
            () => outcomes.ShouldBe([TriageVerdict.ReadyToken, TriageVerdict.NeedsInputToken, TriageVerdict.BlockedToken]),
            () => schema["else"]!["if"]!["properties"]![TriageVerdict.OutcomeProperty]!["const"]!.GetValue<string>().ShouldBe(TriageVerdict.BlockedToken),
            () => schema["else"]!["then"]!["not"]!["required"]!.AsArray().Select(node => node!.GetValue<string>()).ShouldBe([TriageVerdict.DecisionsProperty]),
            () => schema["then"]!.AsObject().Select(pair => pair.Key).ShouldBe(["required"]),
            () => blockedBy["type"]!.GetValue<string>().ShouldBe("array"),
            () => blockedBy["minItems"]!.GetValue<int>().ShouldBe(1),
            () => blockedBy["maxItems"]!.GetValue<int>().ShouldBe(TriageResult.Blocked.MaxBlockers),
            () => blockedBy["items"]!["additionalProperties"]!.GetValue<bool>().ShouldBeFalse(),
            () => blockedBy["items"]!["required"]!.AsArray().Select(node => node!.GetValue<string>()).ShouldBe(["issue", "reason"], ignoreOrder: true),
            () => blockerProperties["issue"]!["type"]!.GetValue<string>().ShouldBe("integer"),
            () => blockerProperties["reason"]!["minLength"]!.GetValue<int>().ShouldBe(1),
            () => blockerProperties["reason"]!["maxLength"]!.GetValue<int>().ShouldBe(TriageBlocker.ReasonMaxLength),
            () => kinds.ShouldBe(TriageVerdict.KindTokens.Keys, ignoreOrder: true),
            () => required.ShouldBe(
                [TriageVerdict.OutcomeProperty, TriageVerdict.KindProperty, VerdictFrictionReader.FrictionProperty],
                ignoreOrder: true),
            () => conditionalOutcome.ShouldBe(TriageVerdict.NeedsInputToken),
            () => conditionallyRequired.ShouldBe([TriageVerdict.QuestionsProperty]),
            () => schema["properties"]![TriageVerdict.QuestionsProperty]!["$ref"]!.GetValue<string>().ShouldBe("#/$defs/questions"),
            () => schema["properties"]!.AsObject().Select(pair => pair.Key).ShouldBe(
                [
                    TriageVerdict.OutcomeProperty,
                    TriageVerdict.KindProperty,
                    TriageVerdict.DemandProperty,
                    TriageVerdict.DemandReasonProperty,
                    TriageVerdict.ScreenshotsProperty,
                    TriageVerdict.ScreenshotsReasonProperty,
                    TriageVerdict.DescriptionItemsProperty,
                    TriageVerdict.QuestionsProperty,
                    TriageVerdict.DecisionsProperty,
                    TriageVerdict.BlockedByProperty,
                    VerdictFrictionReader.FrictionProperty,
                ],
                ignoreOrder: true),
            () => schema["additionalProperties"]!.GetValue<bool>().ShouldBeFalse());
    }

    [Fact]
    public void TheTriageVerdictSchema_DemandMatchesTheTypedReadyVerdict()
    {
        // Arrange
        JsonObject schema = ReadJsonObject(Path.Combine(RolesDirectory, WorkerRole.Triage.Name, WorkerRoleCatalogReader.VerdictSchemaPath));

        // Act
        JsonNode demand = schema["properties"]![TriageVerdict.DemandProperty]!;
        JsonNode reason = schema["properties"]![TriageVerdict.DemandReasonProperty]!;

        // Assert
        schema.ShouldSatisfyAllConditions(
            () => demand["type"]!.GetValue<string>().ShouldBe("string"),
            () => demand["enum"]!.AsArray().Select(node => node!.GetValue<string>()).ShouldBe(TriageVerdict.DemandTokens.Keys, ignoreOrder: true),
            () => demand["description"]!.GetValue<string>().ShouldEndWith("Only with outcome ready."),
            () => reason["type"]!.GetValue<string>().ShouldBe("string"),
            () => reason["minLength"]!.GetValue<int>().ShouldBe(1),
            () => reason["maxLength"]!.GetValue<int>().ShouldBe(TriageResult.Ready.DemandReasonMaxLength),
            () => reason["pattern"]!.GetValue<string>().ShouldBe("^[^\\r\\n]+$"),
            () => reason["description"]!.GetValue<string>().ShouldEndWith("Only with outcome ready."));
    }

    [Fact]
    public void TheTriageVerdictSchema_ScreenshotsMatchTheTypedReadyVerdict()
    {
        // Arrange
        JsonObject schema = ReadJsonObject(Path.Combine(RolesDirectory, WorkerRole.Triage.Name, WorkerRoleCatalogReader.VerdictSchemaPath));

        // Act
        JsonNode screenshots = schema["properties"]![TriageVerdict.ScreenshotsProperty]!;
        JsonNode reason = schema["properties"]![TriageVerdict.ScreenshotsReasonProperty]!;

        // Assert
        schema.ShouldSatisfyAllConditions(
            () => screenshots["type"]!.GetValue<string>().ShouldBe("string"),
            () => screenshots["enum"]!.AsArray().Select(node => node!.GetValue<string>()).ShouldBe(TriageVerdict.ScreenshotsTokens.Keys, ignoreOrder: true),
            () => screenshots["description"]!.GetValue<string>().ShouldEndWith("Only with outcome ready."),
            () => reason["type"]!.GetValue<string>().ShouldBe("string"),
            () => reason["minLength"]!.GetValue<int>().ShouldBe(1),
            () => reason["maxLength"]!.GetValue<int>().ShouldBe(TriageResult.Ready.ScreenshotsReasonMaxLength),
            () => reason["pattern"]!.GetValue<string>().ShouldBe("^[^\\r\\n]+$"),
            () => reason["description"]!.GetValue<string>().ShouldEndWith("Only with outcome ready."));
    }

    [Fact]
    public void TheTriageVerdictSchema_DescriptionItemsMatchTheTypedReadyVerdict()
    {
        // Arrange
        JsonObject schema = ReadJsonObject(Path.Combine(RolesDirectory, WorkerRole.Triage.Name, WorkerRoleCatalogReader.VerdictSchemaPath));

        // Act
        JsonNode items = schema["properties"]![TriageVerdict.DescriptionItemsProperty]!;

        // Assert
        items.ShouldSatisfyAllConditions(
            () => items["type"]!.GetValue<string>().ShouldBe("array"),
            () => items["maxItems"]!.GetValue<int>().ShouldBe(TriageResult.Ready.MaxDescriptionItems),
            () => items["description"]!.GetValue<string>().ShouldEndWith("Only with outcome ready."),
            () => AssertString(items["items"]!, TriageResult.Ready.DescriptionItemMaxLength, singleLine: true),
            () => schema["required"]!.AsArray().Select(node => node!.GetValue<string>()).ShouldNotContain(TriageVerdict.DescriptionItemsProperty));
    }

    [Fact]
    public void TheTriageVerdictSchema_DecisionsMatchTheTypedDecision()
    {
        // Arrange
        JsonObject schema = ReadJsonObject(Path.Combine(RolesDirectory, WorkerRole.Triage.Name, WorkerRoleCatalogReader.VerdictSchemaPath));

        // Act
        JsonNode decisions = schema["properties"]![TriageVerdict.DecisionsProperty]!;
        JsonNode item = decisions["items"]!;
        JsonNode properties = item["properties"]!;

        // Assert
        decisions.ShouldSatisfyAllConditions(
            () => decisions["type"]!.GetValue<string>().ShouldBe("array"),
            () => decisions["maxItems"]!.GetValue<int>().ShouldBe(TriageResult.MaxDecisions),
            () => item["additionalProperties"]!.GetValue<bool>().ShouldBeFalse(),
            () => item["required"]!.AsArray().Select(node => node!.GetValue<string>()).ShouldBe(
                [
                    VerdictDecisionsReader.QuestionProperty,
                    VerdictDecisionsReader.DecisionProperty,
                    VerdictDecisionsReader.GroundProperty,
                    VerdictDecisionsReader.EvidenceProperty,
                ],
                ignoreOrder: true),
            () => properties[VerdictDecisionsReader.QuestionProperty]!["maxLength"]!.GetValue<int>().ShouldBe(TriageDecision.QuestionMaxLength),
            () => properties[VerdictDecisionsReader.QuestionProperty]!["pattern"]!.GetValue<string>().ShouldBe("^[^\\r\\n]+$"),
            () => properties[VerdictDecisionsReader.DecisionProperty]!["maxLength"]!.GetValue<int>().ShouldBe(TriageDecision.DecisionMaxLength),
            () => properties[VerdictDecisionsReader.GroundProperty]!["enum"]!.AsArray().Select(node => node!.GetValue<string>())
                .ShouldBe(VerdictDecisionsReader.GroundTokens.Keys, ignoreOrder: true),
            () => properties[VerdictDecisionsReader.EvidenceProperty]!["minItems"]!.GetValue<int>().ShouldBe(1),
            () => properties[VerdictDecisionsReader.EvidenceProperty]!["maxItems"]!.GetValue<int>().ShouldBe(TriageDecision.MaxEvidence),
            () => properties[VerdictDecisionsReader.EvidenceProperty]!["items"]!["maxLength"]!.GetValue<int>().ShouldBe(TriageDecision.EvidenceMaxLength),
            () => properties[VerdictDecisionsReader.EvidenceProperty]!["items"]!["pattern"]!.GetValue<string>().ShouldBe("^[^\\r\\n]+$"));
    }

    [Theory]
    [InlineData("""{"friction":[],"outcome":"ready","kind":"documentation","demand":"routine","demandReason":"none","screenshots":"none","screenshotsReason":"none"}""", RunVerdictStatus.Done)]
    [InlineData("""{"friction":[],"outcome":"needs_input","kind":"bug","questions":[{"question":"Which page?","problem":"Two are configured.","impact":"Migrations target the wrong one.","options":["SQLite","Postgres"],"recommendation":{"option":"b","reason":"Production runs it."},"evidence":["src/Db.cs:12 opens SQLite"]}]}""", RunVerdictStatus.NeedsInput)]
    [InlineData("""{"friction":[],"outcome":"blocked","kind":"feature","blockedBy":[{"issue":15,"reason":"The retry policy lands there."}]}""", RunVerdictStatus.Done)]
    [InlineData("""{"friction":[],"outcome":"ready","kind":"feature","demand":"routine","demandReason":"none","screenshots":"none","screenshotsReason":"none","decisions":[{"question":"Which retry cap?","decision":"Three attempts.","ground":"settled_business","evidence":["src/Retry.cs:8 caps at three"]}]}""", RunVerdictStatus.Done)]
    [InlineData("""{"friction":[],"outcome":"ready","kind":"feature","demand":"routine","demandReason":"none","screenshots":"none","screenshotsReason":"none","descriptionItems":["The commands run and their outcome (AC 8)."]}""", RunVerdictStatus.Done)]
    public void ASampleMatchingTheTriageVerdictSchema_ParsesWithTheTriageVerdictParser(string sample, RunVerdictStatus expected)
    {
        // Act
        RunVerdict verdict = new TriageVerdictParser().Parse(JsonNode.Parse(sample)!.AsObject());

        // Assert
        verdict.Status.ShouldBe(expected);
    }

    private static readonly string[] ReviewCategories =
        ["correctness", "criteria", "tests", "security", "quality", "design", "conventions"];

    [Fact]
    public void TheReviewRole_HasAVerdictSchema()
    {
        // Act
        WorkerRoleCatalogContent catalog = LoadRepositoryCatalog();

        // Assert
        catalog.Find(WorkerRole.Review).ShouldNotBeNull().VerdictSchema.ShouldNotBeNull();
    }

    [Fact]
    public void TheReviewPluginManifest_NamesTheRoleAndStatesItsPurpose()
    {
        // Arrange
        JsonObject manifest = ReadJsonObject(
            Path.Combine(RolesDirectory, WorkerRole.Review.Name, WorkerRoleCatalogReader.PluginManifestPath));

        // Act
        RolePlugin plugin = LoadRepositoryCatalog().Find(WorkerRole.Review).ShouldNotBeNull().Plugin;

        // Assert
        manifest.ShouldSatisfyAllConditions(
            () => manifest["name"]!.GetValue<string>().ShouldBe("foundry-role-review"),
            () => plugin.Description.ShouldNotBeNullOrWhiteSpace());
    }

    [Fact]
    public void TheReviewVerdictSchema_RequiresExactlyTheSevenTopLevelPropertiesAndNoOutcome()
    {
        // Arrange
        JsonObject schema = ReadReviewSchema();

        // Act
        string[] properties = [.. schema["properties"]!.AsObject().Select(pair => pair.Key)];
        string[] required = [.. schema["required"]!.AsArray().Select(node => node!.GetValue<string>())];

        // Assert
        schema.ShouldSatisfyAllConditions(
            () => properties.ShouldBe(
                ["summary", "findings", "dimensions", "criteria", "tests", "scanFindings", "friction"],
                ignoreOrder: true),
            () => required.ShouldBe(properties, ignoreOrder: true),
            () => properties.ShouldNotContain("outcome"),
            () => schema["summary"].ShouldBeNull(),
            () => schema["properties"]!["summary"]!["minLength"]!.GetValue<int>().ShouldBe(1),
            () => schema["properties"]!["summary"]!["maxLength"]!.GetValue<int>().ShouldBe(300));
    }

    [Fact]
    public void TheReviewVerdictSchema_ForbidsAdditionalPropertiesOnEveryObject()
    {
        // Arrange
        JsonObject schema = ReadReviewSchema();
        List<string> open = [];

        // Act
        CollectOpenObjects(schema, "$", open);

        // Assert
        open.ShouldBeEmpty();
    }

    [Fact]
    public void TheReviewVerdictSchemaFindings_MatchTheIssueContract()
    {
        // Arrange
        JsonObject schema = ReadReviewSchema();

        // Act
        JsonNode findings = schema["properties"]!["findings"]!;
        JsonNode item = findings["items"]!;
        JsonNode properties = item["properties"]!;
        JsonNode rule = properties["rule"]!;

        // Assert
        findings.ShouldSatisfyAllConditions(
            () => findings["minItems"]!.GetValue<int>().ShouldBe(0),
            () => findings["maxItems"]!.GetValue<int>().ShouldBe(50),
            () => StringsOf(item["required"]).ShouldBe(["path", "severity", "category", "body"], ignoreOrder: true),
            () => properties.AsObject().Select(pair => pair.Key)
                .ShouldBe(["path", "line", "severity", "category", "rule", "body"], ignoreOrder: true),
            () => properties["path"]!["type"]!.GetValue<string>().ShouldBe("string"),
            () => properties["line"]!["type"]!.GetValue<string>().ShouldBe("integer"),
            () => properties["line"]!["minimum"]!.GetValue<int>().ShouldBe(1),
            () => StringsOf(properties["severity"]!["enum"]).ShouldBe(["blocking", "advisory"]),
            () => StringsOf(properties["category"]!["enum"]).ShouldBe(ReviewCategories),
            () => rule["required"].ShouldBeNull(),
            () => rule["properties"]!.AsObject().Select(pair => pair.Key).ShouldBe(["principle", "file", "quote"], ignoreOrder: true),
            () => properties["body"]!["minLength"]!.GetValue<int>().ShouldBe(1),
            () => properties["body"]!["maxLength"]!.GetValue<int>().ShouldBe(300),
            () => properties["body"]!["pattern"]!.GetValue<string>().ShouldBe(SingleLinePattern));
    }

    [Fact]
    public void TheReviewVerdictSchemaDimensions_RequireEveryCategoryWithAStatusAndANote()
    {
        // Arrange
        JsonObject schema = ReadReviewSchema();

        // Act
        JsonNode dimensions = schema["properties"]!["dimensions"]!;
        JsonNode dimension = schema["$defs"]!["dimension"]!;

        // Assert
        dimensions.ShouldSatisfyAllConditions(
            () => StringsOf(dimensions["required"]).ShouldBe(ReviewCategories, ignoreOrder: true),
            () => dimensions["properties"]!.AsObject().Select(pair => pair.Key).ShouldBe(ReviewCategories, ignoreOrder: true),
            () => dimensions["properties"]!.AsObject().ShouldAllBe(
                pair => pair.Value!["$ref"]!.GetValue<string>() == "#/$defs/dimension"),
            () => StringsOf(dimension["required"]).ShouldBe(["status", "note"], ignoreOrder: true),
            () => StringsOf(dimension["properties"]!["status"]!["enum"]).ShouldBe(["checked", "not_applicable"]),
            () => dimension["properties"]!["note"]!["maxLength"]!.GetValue<int>().ShouldBe(500));
    }

    [Fact]
    public void TheReviewVerdictSchemaCriteriaAndTests_MatchTheIssueContract()
    {
        // Arrange
        JsonObject schema = ReadReviewSchema();

        // Act
        JsonNode criteria = schema["properties"]!["criteria"]!;
        JsonNode criterion = criteria["items"]!["properties"]!;
        JsonNode tests = schema["properties"]!["tests"]!;
        JsonNode testProperties = tests["properties"]!;

        // Assert
        criteria.ShouldSatisfyAllConditions(
            () => criteria["minItems"]!.GetValue<int>().ShouldBe(0),
            () => criteria["maxItems"]!.GetValue<int>().ShouldBe(50),
            () => StringsOf(criteria["items"]!["required"]).ShouldBe(["id", "status", "evidence"], ignoreOrder: true),
            () => criterion["id"]!["pattern"]!.GetValue<string>().ShouldBe("^AC[0-9]+$"),
            () => StringsOf(criterion["status"]!["enum"]).ShouldBe(["met", "unmet", "not_verifiable", "covered_by_checks"]),
            () => criterion["evidence"]!["maxLength"]!.GetValue<int>().ShouldBe(200),
            () => criterion["evidence"]!["pattern"]!.GetValue<string>().ShouldBe(SingleLinePattern),
            () => StringsOf(tests["required"]).ShouldBe(["assessment", "reason", "coveringTests"], ignoreOrder: true),
            () => StringsOf(testProperties["assessment"]!["enum"]).ShouldBe(["adequate", "missing", "not_needed"]),
            () => testProperties["reason"]!["maxLength"]!.GetValue<int>().ShouldBe(200),
            () => testProperties["reason"]!["pattern"]!.GetValue<string>().ShouldBe(SingleLinePattern),
            () => testProperties["coveringTests"]!["minItems"]!.GetValue<int>().ShouldBe(0),
            () => testProperties["coveringTests"]!["maxItems"]!.GetValue<int>().ShouldBe(50),
            () => testProperties["coveringTests"]!["items"]!["type"]!.GetValue<string>().ShouldBe("string"));
    }

    [Fact]
    public void TheReviewVerdictSchemaScanFindings_MatchTheIssueContract()
    {
        // Arrange
        JsonObject schema = ReadReviewSchema();

        // Act
        JsonNode scanFindings = schema["properties"]!["scanFindings"]!;
        JsonNode answer = scanFindings["items"]!;
        JsonNode answerProperties = answer["properties"]!;

        // Assert
        scanFindings.ShouldSatisfyAllConditions(
            () => scanFindings["type"]!.GetValue<string>().ShouldBe("array"),
            () => scanFindings["minItems"]!.GetValue<int>().ShouldBe(0),
            () => scanFindings["maxItems"]!.GetValue<int>().ShouldBe(DependencyScanFacts.MaxReviewedFindings),
            () => DependencyScanFacts.MaxReviewedFindings.ShouldBe(200),
            () => scanFindings["description"].ShouldNotBeNull(),
            () => answer["additionalProperties"]!.GetValue<bool>().ShouldBeFalse(),
            () => StringsOf(answer["required"]).ShouldBe(["id", "disposition", "evidence"], ignoreOrder: true),
            () => answerProperties.AsObject().ShouldAllBe(pair => pair.Value!["description"] != null),
            () => answerProperties["id"]!["pattern"]!.GetValue<string>().ShouldBe("^SF[0-9]+$"),
            () => StringsOf(answerProperties["disposition"]!["enum"]).ShouldBe(["blocking", "advisory", "not_exploitable"]),
            () => answerProperties["evidence"]!["maxLength"]!.GetValue<int>().ShouldBe(200),
            () => answerProperties["evidence"]!["pattern"]!.GetValue<string>().ShouldBe(SingleLinePattern));
    }

    [Fact]
    public void TheReviewSystemPrompt_TellsTheReviewerWhereTheChangeIsAndHowToGradeIt()
    {
        // Arrange
        string prompt = ReadSystemPrompt(WorkerRole.Review.Name);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("`/handoff/in/review/diff.patch`"),
            () => prompt.ShouldContain("The checkout in your working directory is the reviewed commit."),
            () => prompt.ShouldContain("answer every one in `dimensions`"),
            () => ReviewCategories.ShouldAllBe(category => prompt.Contains($"- `{category}`: ", StringComparison.Ordinal)),
            () => prompt.ShouldContain("Answer every listed acceptance criterion in `criteria` by its `AC` id"),
            () => prompt.ShouldContain("Answer every introduced dependency finding in `scanFindings` by its `SF` id"),
            () => prompt.ShouldContain("When no `SF` id is listed, `scanFindings` is empty."),
            () => prompt.ShouldContain("A `blocking` finding in `quality`, `design` or `conventions` must cite a rule"),
            () => prompt.ShouldContain("`design.1`"),
            () => prompt.ShouldContain("`CLAUDE.md`, `AGENTS.md`, `.editorconfig`"),
            () => prompt.ShouldContain("verbatim quote"),
            () => prompt.ShouldContain("A finding without a rule is `advisory`."),
            () => prompt.ShouldContain(
                "A finding that cites only a Language Rule is `advisory`; a defect the rule guards against blocks through `design.1`-`design.3`."),
            () => prompt.ShouldContain("by its observable result in the diff"),
            () => prompt.ShouldContain("`foundry-role-review:security-review`"));
    }

    [Fact]
    public void TheReviewSystemPrompt_SaysTheDiffGateRevertsBinaryAndOversizedFilesNoRunCanDeliver()
    {
        // Arrange
        string prompt = ReadSystemPrompt(WorkerRole.Review.Name);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("Foundry's diff gate reverts every file a run adds or changes that is binary or larger than 5 MiB"),
            () => prompt.ShouldContain($"({SystemPromptBuilder.DiffGateMaxFileBytes} bytes)"),
            () => prompt.ShouldContain("a NUL byte in its first 8000 bytes"),
            () => prompt.ShouldContain("No run can deliver such a file, so never ask a fix run to commit it."));
    }

    [Fact]
    public void TheReviewSystemPrompt_RaisesAChangeThatWeakensTheChecksScriptAsAFinding()
    {
        // Arrange
        string prompt = ReadSystemPrompt(WorkerRole.Review.Name);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain($"A change that weakens `{ChecksScript.Path}` or drops tests from it is a finding."),
            () => prompt.ShouldContain("removing or skipping a build, test or lint step"),
            () => prompt.ShouldContain("masking an exit code"),
            () => prompt.ShouldContain("letting a missing tool pass instead of exiting 127"));
    }

    public static TheoryData<string> RolesReadingTheDocsIndex => ["implement", "triage", "review"];

    [Theory]
    [MemberData(nameof(RolesReadingTheDocsIndex))]
    public void RoleSystemPrompt_TellsTheRunToOpenTheIndexedDocumentsThatCoverTheWork(string roleName)
    {
        // Act
        string prompt = ReadSystemPrompt(roleName);

        // Assert
        prompt.ShouldContain(
            "When the repository has `docs/README.md`, read it and open each document it lists that covers the work.");
    }

    [Fact]
    public void TheReviewSystemPrompt_RaisesALoosenedDocsRuleTheIssueDidNotAskForAsAFinding()
    {
        // Act
        string prompt = ReadSystemPrompt(WorkerRole.Review.Name);

        // Assert
        prompt.ShouldContain(
            "A change that loosens a rule documented under `docs/` without the issue asking for it is a finding.");
    }

    [Fact]
    public void TheReviewSystemPrompt_CountsDocumentsUnderDocsAsConventionFiles()
    {
        // Act
        string prompt = ReadSystemPrompt(WorkerRole.Review.Name);

        // Assert
        prompt.ShouldContain(
            "Convention files are `CLAUDE.md`, `AGENTS.md`, `.editorconfig`, documents under `docs/`, a contributing guide");
    }

    [Fact]
    public void TheCodePrinciples_EndByPlacingConventionsUnderDocs()
    {
        // Arrange
        string path = Path.Combine(RolesDirectory, WorkerRole.SharedFolder, "prompts", "principles", "code.md");

        // Act
        string lastBullet = File.ReadAllLines(path).Last(line => line.StartsWith("- ", StringComparison.Ordinal));

        // Assert
        lastBullet.ShouldBe(
            "- A convention, recipe or reference text goes in a document under `docs/` that `docs/README.md` lists with when to read it. "
            + "`CLAUDE.md` changes only when the issue asks for it or the change makes one of its lines false.");
    }

    [Fact]
    public void TheReviewSystemPrompt_JudgesEachCriterionAsTheClarificationLogLeavesItOnce()
    {
        // Arrange
        string prompt = ReadSystemPrompt(WorkerRole.Review.Name);

        // Act
        int occurrences = prompt.Split("as the clarification log leaves it").Length - 1;

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => occurrences.ShouldBe(1),
            () => prompt.ShouldContain("cite the round"),
            () => prompt.ShouldNotContain(SystemPromptBuilder.PersonInputPrecedenceRule));
    }

    [Fact]
    public void TheReviewSecuritySkill_HoldsTheWholeChecklistInOneFile()
    {
        // Arrange
        string skillDirectory = Path.Combine(RolesDirectory, WorkerRole.Review.Name, "skills", "security-review");
        RolePlugin plugin = LoadRepositoryCatalog().Find(WorkerRole.Review).ShouldNotBeNull().Plugin;

        // Act
        string skill = File.ReadAllText(Path.Combine(skillDirectory, "SKILL.md"));

        // Assert
        skill.ShouldSatisfyAllConditions(
            () => plugin.Skills.Select(component => component.Name).ShouldBe(["security-review"]),
            () => Directory.GetFileSystemEntries(skillDirectory).Select(Path.GetFileName).ShouldBe(["SKILL.md"]),
            () => skill.ShouldContain("## Injection"),
            () => skill.ShouldContain("## Authentication and authorization"),
            () => skill.ShouldContain("## Secrets"),
            () => skill.ShouldContain("## Input validation at boundaries"),
            () => skill.ShouldContain("## Cryptography"),
            () => skill.ShouldContain("## Unsafe deserialization"),
            () => skill.ShouldContain("## Path traversal"),
            () => skill.ShouldContain("## Server-side request forgery"),
            () => skill.ShouldContain("## Dependencies"),
            () => skill.ShouldContain("`scanFindings`"));
    }

    [Fact]
    public void WhenTheReviewRolePromptIsRendered_CarriesTheImplementPrinciplesWithTheirIds()
    {
        // Arrange
        WorkerRoleCatalogContent catalog = LoadRepositoryCatalog();
        WorkerRoleDefinition review = catalog.Find(WorkerRole.Review).ShouldNotBeNull();

        // Act
        Result<string> result = SystemPromptBuilder.BuildRestricted(
            catalog.PrinciplesFor(WorkerRole.Review),
            42,
            review.SystemPromptTemplate,
            new IssueContent("Add retry", "Retry webhook delivery.", [], SpecHashFixtures.Any),
            toolchain: ToolchainFixtures.With(csharpLs: false));

        // Assert
        string prompt = result.ShouldBeOfType<Result<string>.Success>().Value;
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain(catalog.PrinciplesFor(WorkerRole.Implement)),
            () => catalog.Principles.IdsFor(WorkerRole.Review.PrincipleSections)
                .ShouldAllBe(id => prompt.Contains($"- [{id}] ", StringComparison.Ordinal)));
    }

    [Fact]
    public void EveryRepositoryPrincipleBullet_RendersWithItsSectionIdAndPosition()
    {
        // Arrange
        WorkerRoleCatalogContent catalog = LoadRepositoryCatalog();

        // Act
        string all = catalog.Principles.AssembleAll();

        // Assert
        PrincipleSectionNames.All.ShouldAllBe(section =>
            catalog.Principles.TextOf(section).Split('\n').Count(line => line.StartsWith("- ", StringComparison.Ordinal))
                == all.Split('\n').Count(line => line.StartsWith($"- [{section.ToIdPrefix()}.", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheReviewVerdictSchema_MatchesTheTypedReviewVerdict()
    {
        // Arrange
        JsonObject schema = ReadReviewSchema();

        // Act
        JsonNode properties = schema["properties"]!;
        JsonNode finding = properties[ReviewVerdict.FindingsProperty]!["items"]!;
        JsonNode findingProperties = finding["properties"]!;
        JsonNode dimension = schema["$defs"]!["dimension"]!;
        JsonNode criterion = properties[ReviewVerdict.CriteriaProperty]!["items"]!;
        JsonNode tests = properties[ReviewVerdict.TestsProperty]!;
        JsonNode scanFinding = properties[ReviewVerdict.ScanFindingsProperty]!["items"]!;

        // Assert
        schema.ShouldSatisfyAllConditions(
            () => properties.AsObject().Select(pair => pair.Key).ShouldBe(ReviewVerdict.TopLevelProperties, ignoreOrder: true),
            () => findingProperties.AsObject().Select(pair => pair.Key).ShouldBe(ReviewVerdict.FindingProperties, ignoreOrder: true),
            () => findingProperties[ReviewVerdict.RuleProperty]!["properties"]!.AsObject().Select(pair => pair.Key)
                .ShouldBe(ReviewVerdict.RuleProperties, ignoreOrder: true),
            () => StringsOf(findingProperties[ReviewVerdict.SeverityProperty]!["enum"]).ShouldBe(ReviewVerdict.SeverityTokens.Keys, ignoreOrder: true),
            () => StringsOf(findingProperties[ReviewVerdict.CategoryProperty]!["enum"])
                .ShouldBe(ReviewVerdict.CategoryTokens.Select(pair => pair.Key)),
            () => properties[ReviewVerdict.DimensionsProperty]!["properties"]!.AsObject().Select(pair => pair.Key)
                .ShouldBe(ReviewVerdict.CategoryTokens.Select(pair => pair.Key), ignoreOrder: true),
            () => dimension["properties"]!.AsObject().Select(pair => pair.Key).ShouldBe(ReviewVerdict.DimensionProperties, ignoreOrder: true),
            () => StringsOf(dimension["properties"]![ReviewVerdict.StatusProperty]!["enum"])
                .ShouldBe(ReviewVerdict.DimensionAnswerTokens.Keys, ignoreOrder: true),
            () => criterion["properties"]!.AsObject().Select(pair => pair.Key).ShouldBe(ReviewVerdict.CriterionProperties, ignoreOrder: true),
            () => criterion["properties"]![ReviewVerdict.IdProperty]!["pattern"]!.GetValue<string>().ShouldBe(ReviewVerdict.CriterionIdPattern),
            () => StringsOf(criterion["properties"]![ReviewVerdict.StatusProperty]!["enum"])
                .ShouldBe(ReviewVerdict.CriterionStatusTokens.Keys, ignoreOrder: true),
            () => tests["properties"]!.AsObject().Select(pair => pair.Key).ShouldBe(ReviewVerdict.TestsProperties, ignoreOrder: true),
            () => StringsOf(tests["properties"]![ReviewVerdict.AssessmentProperty]!["enum"])
                .ShouldBe(ReviewVerdict.AssessmentTokens.Keys, ignoreOrder: true),
            () => scanFinding["properties"]!.AsObject().Select(pair => pair.Key).ShouldBe(ReviewVerdict.ScanFindingProperties, ignoreOrder: true),
            () => scanFinding["properties"]![ReviewVerdict.IdProperty]!["pattern"]!.GetValue<string>().ShouldBe(ReviewVerdict.ScanFindingIdPattern),
            () => StringsOf(scanFinding["properties"]![ReviewVerdict.DispositionProperty]!["enum"])
                .ShouldBe(ReviewVerdict.DispositionTokens.Keys, ignoreOrder: true));
    }

    [Theory]
    [InlineData("""{"friction":[],"summary":"Adds retry.","findings":[{"path":"src/a.cs","line":4,"severity":"blocking","category":"design","rule":{"principle":"design.1"},"body":"Stringly typed."},{"path":"src/b.cs","severity":"advisory","category":"quality","body":"Long method."}],"dimensions":{"correctness":{"status":"checked","note":"Read it."},"criteria":{"status":"checked","note":"All met."},"tests":{"status":"checked","note":"Covered."},"security":{"status":"not_applicable","note":"No input."},"quality":{"status":"checked","note":"One."},"design":{"status":"checked","note":"One."},"conventions":{"status":"checked","note":"Fine."}},"criteria":[{"id":"AC1","status":"met","evidence":"Test X."}],"tests":{"assessment":"adequate","reason":"Covered.","coveringTests":["tests/a_test.go"]},"scanFindings":[{"id":"SF1","disposition":"not_exploitable","evidence":"Never calls the parser."}]}""", RunVerdictStatus.Done)]
    [InlineData("""{"summary":"Adds retry.","findings":[],"dimensions":{},"criteria":[],"tests":{"assessment":"adequate","reason":"","coveringTests":[]}}""", RunVerdictStatus.Invalid)]
    public void ASampleMatchingTheReviewVerdictSchema_ParsesWithTheReviewVerdictParser(string sample, RunVerdictStatus expected)
    {
        // Act
        RunVerdict verdict = new ReviewVerdictParser().Parse(JsonNode.Parse(sample)!.AsObject());

        // Assert
        verdict.Status.ShouldBe(expected);
    }

    private static JsonObject ReadReviewSchema() =>
        ReadJsonObject(Path.Combine(RolesDirectory, WorkerRole.Review.Name, WorkerRoleCatalogReader.VerdictSchemaPath));

    private static string[] StringsOf(JsonNode? array) =>
        [.. array.ShouldNotBeNull().AsArray().Select(node => node!.GetValue<string>())];

    private static void CollectOpenObjects(JsonNode? node, string path, List<string> open)
    {
        switch (node)
        {
            case JsonObject obj:
                bool isObjectSchema = obj["type"] is JsonValue type && type.GetValueKind() == JsonValueKind.String
                    && type.GetValue<string>() == "object";
                bool closed = obj["additionalProperties"] is JsonValue additional
                    && additional.GetValueKind() == JsonValueKind.False;

                if (isObjectSchema && !closed)
                {
                    open.Add(path);
                }

                foreach (KeyValuePair<string, JsonNode?> property in obj)
                {
                    CollectOpenObjects(property.Value, $"{path}.{property.Key}", open);
                }

                break;
            case JsonArray array:
                for (int index = 0; index < array.Count; index++)
                {
                    CollectOpenObjects(array[index], $"{path}[{index}]", open);
                }

                break;
        }
    }

    private static IEnumerable<string> ForbiddenTopLevelKeywordsIn(WorkerRoleDefinition role)
    {
        if (role.VerdictSchema is not { } verdictSchema)
        {
            return [];
        }

        JsonObject schema = JsonNode.Parse(verdictSchema).ShouldNotBeNull().AsObject();

        return ForbiddenTopLevelKeywords
            .Where(schema.ContainsKey)
            .Select(keyword => $"{role.Role.Name}: {keyword}");
    }

    private static JsonObject ReadJsonObject(string path) =>
        JsonNode.Parse(File.ReadAllText(path))!.AsObject();

    private static void CollectReferences(JsonNode? node, List<string> references)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (KeyValuePair<string, JsonNode?> property in obj)
                {
                    if (property.Key == "$ref" && property.Value is JsonValue value)
                    {
                        references.Add(value.GetValue<string>());
                    }
                    else
                    {
                        CollectReferences(property.Value, references);
                    }
                }

                break;
            case JsonArray array:
                foreach (JsonNode? item in array)
                {
                    CollectReferences(item, references);
                }

                break;
        }
    }

    [Fact]
    public void WhenTheImplementRolePromptIsRendered_PlacesTheRepositoryPrinciplesBeforeTheApplyLine()
    {
        // Arrange
        const string applyLine = "Apply the engineering principles above to every change.";
        WorkerRoleCatalogContent catalog = LoadRepositoryCatalog();
        WorkerRoleDefinition implement = catalog.Find(WorkerRole.Implement).ShouldNotBeNull();
        string principles = catalog.PrinciplesFor(WorkerRole.Implement);

        // Act
        Result<string> result = SystemPromptBuilder.Build(
            principles,
            42,
            implement.SystemPromptTemplate,
            new DispatchContext.Fresh("feat/42-title"),
            new IssueContent("Add retry", "Retry webhook delivery.", [], SpecHashFixtures.Any),
            timeoutMinutes: 120,
            toolchain: ToolchainFixtures.With(docker: false, csharpLs: false), defaultBranchHead: CommitShaFixtures.DefaultBranchHead);

        // Assert
        string prompt = result.ShouldBeOfType<Result<string>.Success>().Value;
        prompt.ShouldSatisfyAllConditions(
            () => prompt.Split(principles).Length.ShouldBe(2),
            () => prompt.IndexOf(principles, StringComparison.Ordinal)
                .ShouldBeLessThan(prompt.IndexOf(applyLine, StringComparison.Ordinal)),
            () => prompt.ShouldNotContain("Test-driven development:"),
            () => prompt.ShouldNotContain(RolePromptPlaceholders.IssueNumber),
            () => prompt.ShouldNotContain(RolePromptPlaceholders.IssueContent),
            () => prompt.ShouldContain("Foundry read the issue's title, body and comments"),
            () => prompt.ShouldContain("<issue-title>Add retry</issue-title>"),
            () => prompt.ShouldNotContain("read the full issue from the provider"));
    }

    [Fact]
    public void TheImplementTaskPrompt_AsksForTheImplementationCommittedOnTheProvidedBranchNotAPushOrPullRequest()
    {
        // Arrange
        WorkerRoleDefinition implement = LoadRepositoryCatalog().Find(WorkerRole.Implement).ShouldNotBeNull();

        // Act
        string task = implement.TaskPromptTemplate;

        // Assert
        task.ShouldSatisfyAllConditions(
            () => task.ShouldContain("commit", Case.Insensitive),
            () => task.ShouldContain("branch Foundry provides"),
            () => task.ShouldNotContain("push", Case.Insensitive),
            () => task.ShouldNotContain("pull request", Case.Insensitive));
    }

    [Theory]
    [MemberData(nameof(RoleNames))]
    public void NoRolePrompt_AsksTheAgentToPushOrOpenAPullRequest(string roleName)
    {
        // Arrange
        string[] prompts =
        [
            File.ReadAllText(Path.Combine(RolesDirectory, roleName, WorkerRoleCatalogReader.SystemPromptPath)),
            File.ReadAllText(Path.Combine(RolesDirectory, roleName, WorkerRoleCatalogReader.TaskPromptPath)),
        ];

        // Assert
        prompts.ShouldSatisfyAllConditions(
            () => prompts.ShouldAllBe(prompt => !prompt.Contains("push", StringComparison.OrdinalIgnoreCase)),
            () => prompts.ShouldAllBe(prompt => !prompt.Contains("open a pull request", StringComparison.OrdinalIgnoreCase)));
    }

    [Theory]
    [InlineData(PrincipleSection.Testing, "Testing (where a test runner exists):")]
    [InlineData(PrincipleSection.Design, "Design:")]
    [InlineData(PrincipleSection.Code, "Code:")]
    [InlineData(PrincipleSection.DomainModelling, "Domain modelling (where the code models a business domain):")]
    public void EachPrincipleSectionFile_OpensWithItsScopingHeading(PrincipleSection section, string heading)
    {
        // Arrange
        WorkerRoleCatalogContent catalog = LoadRepositoryCatalog();

        // Act
        string text = catalog.Principles.TextOf(section);

        // Assert
        text.ShouldStartWith(heading + "\n");
    }

    [Fact]
    public void TheFramingFile_OpensWithTheFramingLine()
    {
        // Arrange
        WorkerRoleCatalogContent catalog = LoadRepositoryCatalog();

        // Act
        string framing = catalog.Principles.Framing;

        // Assert
        framing.ShouldStartWith(
            "Engineering principles. The repository's own style, testing and design conventions win where they differ; the safety rules above always apply.\n");
    }

    [Fact]
    public void TheFramingFile_SaysPrivatePackageSourcesRestoreThroughFoundry()
    {
        // Arrange
        WorkerRoleCatalogContent catalog = LoadRepositoryCatalog();

        // Act
        string framing = catalog.Principles.Framing;

        // Assert
        framing.ShouldSatisfyAllConditions(
            () => framing.ShouldContain("Private package sources restore through Foundry"),
            () => framing.ShouldContain("never edit `nuget.config` to fix a restore failure"),
            () => framing.ShouldContain("Foundry restores the repository's dotnet tools before your run starts."),
            () => framing.ShouldContain("--config \"$RestoreConfigFile\""));
    }

    [Fact]
    public void WhenTheTriageRolePromptIsRendered_CarriesOnlyTheDesignAndDomainModellingPrinciples()
    {
        // Arrange
        const string judgeLine = "Judge the work against the engineering principles above.";
        WorkerRoleCatalogContent catalog = LoadRepositoryCatalog();
        WorkerRoleDefinition triage = catalog.Find(WorkerRole.Triage).ShouldNotBeNull();
        string principles = catalog.PrinciplesFor(WorkerRole.Triage);

        // Act
        Result<string> result = SystemPromptBuilder.BuildRestricted(
            principles,
            42,
            triage.SystemPromptTemplate,
            new IssueContent("Add retry", "Retry webhook delivery.", [], SpecHashFixtures.Any),
            toolchain: ToolchainFixtures.With(csharpLs: false));

        // Assert
        string prompt = result.ShouldBeOfType<Result<string>.Success>().Value;
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain(catalog.Principles.Framing + "\n\nDesign:\n- [design.1] "),
            () => prompt.ShouldContain("\n- [domain.1] "),
            () => prompt.ShouldNotContain("[testing."),
            () => prompt.ShouldNotContain("[code."),
            () => prompt.IndexOf(principles, StringComparison.Ordinal)
                .ShouldBeLessThan(prompt.IndexOf(judgeLine, StringComparison.Ordinal)));
    }

    [Fact]
    public void TheTriageSystemPrompt_PointsAtTheSuppliedIssuesForPrecedentAndQuestions()
    {
        // Arrange
        string prompt = ReadSystemPrompt(WorkerRole.Triage.Name);

        // Act
        string[] lines = prompt.Split('\n');

        // Assert
        lines.ShouldSatisfyAllConditions(
            () => lines.ShouldContain("- Use the referenced issues and the open-issue list for related work and precedent."),
            () => lines.ShouldContain(
                "- Ask only what the rule above says to ask, and only what the code, its docs and the supplied issues leave open."));
    }

    [Fact]
    public void TheTriageSystemPrompt_ReturnsBlockedWhenTheWorkNeedsAnOpenIssueFirst()
    {
        // Arrange
        string prompt = ReadSystemPrompt(WorkerRole.Triage.Name);
        const string AcceptanceSentence =
            "When the work needs an open issue to land first, return `blocked`. That is a referenced issue with `state=\"open\"` or an entry in the open-issue list. "
            + "Name each such issue with the reason the work needs it. Judge readiness only when nothing it needs is open.";
        const string BlockerLimits =
            "Name only issues from the referenced issues and the open-issue list shown above, each once, at most 50, each with a short reason.";

        // Act
        string[] paragraphs = prompt.Split("\n\n");

        // Assert
        paragraphs.ShouldSatisfyAllConditions(
            () => paragraphs.ShouldContain(AcceptanceSentence),
            () => paragraphs.ShouldContain(BlockerLimits),
            () => Array.IndexOf(paragraphs, AcceptanceSentence).ShouldBe(
                Array.FindIndex(paragraphs, paragraph => paragraph.StartsWith("Foundry holds this issue until", StringComparison.Ordinal)) + 1));
    }

    [Theory]
    [InlineData("triage")]
    [InlineData("implement")]
    public void RoleSystemPrompt_StatesFoundryHoldsTheIssueUntilItsBlockersClose(string roleName)
    {
        // Arrange
        const string statement =
            "Foundry holds this issue until its `blocked_by` issues close. Read another issue's state and its closing merge request from the referenced issues. Never ask whether another issue has merged, or whether to wait for it.";

        // Act
        string prompt = ReadSystemPrompt(roleName);

        // Assert
        prompt.ShouldContain(statement);
    }

    [Fact]
    public void TheImplementSystemPrompt_NamesTheReferencedIssuesAndPointsAtThemForPrecedent()
    {
        // Arrange
        string prompt = ReadSystemPrompt(WorkerRole.Implement.Name);

        // Act
        string[] lines = prompt.Split('\n');

        // Assert
        lines.ShouldSatisfyAllConditions(
            () => lines[0].ShouldContain("Foundry read the issue's title, body and comments, and the issues it references, when it dispatched this run"),
            () => lines.ShouldContain("Use the referenced issues and the open-issue list for related work and precedent."));
    }

    private static string ReadSystemPrompt(string roleName) =>
        File.ReadAllText(Path.Combine(RolesDirectory, roleName, WorkerRoleCatalogReader.SystemPromptPath))
            .Replace("\r\n", "\n", StringComparison.Ordinal);

    public static TheoryData<string> RolesCarryingTheDecisionRule => ["triage", "implement", "review"];

    [Theory]
    [MemberData(nameof(RolesCarryingTheDecisionRule))]
    public void WhenARolePromptIsRendered_CarriesTheRepositoryDecisionRuleOnce(string roleName)
    {
        // Arrange
        WorkerRole role = WorkerRole.FromStored(roleName);
        WorkerRoleCatalogContent catalog = LoadRepositoryCatalog();
        WorkerRoleDefinition definition = catalog.Find(role).ShouldNotBeNull();
        IssueContent issue = new("Add retry", "Retry webhook delivery.", [], SpecHashFixtures.Any);

        // Act
        Result<string> result = role.Capability == WorkerCapability.Restricted
            ? SystemPromptBuilder.BuildRestricted(
                catalog.PrinciplesFor(role),
                42,
                definition.SystemPromptTemplate,
                issue,
                ToolchainFixtures.With(csharpLs: false),
                decisionRule: catalog.DecisionRuleFor(role))
            : SystemPromptBuilder.Build(
                catalog.PrinciplesFor(role),
                42,
                definition.SystemPromptTemplate,
                new DispatchContext.Fresh("feat/42-title"),
                issue,
                timeoutMinutes: 120,
                toolchain: ToolchainFixtures.With(docker: false, csharpLs: false), defaultBranchHead: CommitShaFixtures.DefaultBranchHead,
                decisionRule: catalog.DecisionRuleFor(role));

        // Assert
        string prompt = result.ShouldBeOfType<Result<string>.Success>().Value;
        prompt.Split(catalog.DecisionRule).Length.ShouldBe(2);
    }

    [Fact]
    public void TheDecisionRule_IsNotAPrincipleSection()
    {
        // Arrange
        string rule = LoadRepositoryCatalog().DecisionRule;

        // Assert
        rule.ShouldSatisfyAllConditions(
            () => rule.ShouldNotMatch(@"\[(testing|design|code|domain)\.\d+\]"),
            () => rule.ShouldNotContain("conventions win"));
    }

    [Fact]
    public void TheDecisionRule_AsksOnlyAboutUncertainBusinessLogicAndImportantDetailsAndDecidesTheRest()
    {
        // Arrange
        string rule = LoadRepositoryCatalog().DecisionRule;

        // Assert
        rule.ShouldSatisfyAllConditions(
            () => rule.ShouldContain("uncertain business logic"),
            () => rule.ShouldContain("important"),
            () => rule.ShouldContain("`settled_business`"),
            () => rule.ShouldContain("`implementation_detail`"),
            () => rule.ShouldContain("`file:line`"));
    }

    [Fact]
    public void TheReviewSystemPrompt_RaisesADecisionThatShouldHaveBeenAskedAsAnAdvisoryFinding()
    {
        // Arrange
        string prompt = ReadSystemPrompt(WorkerRole.Review.Name);

        // Assert
        prompt.ShouldContain(
            "A decision in the clarification log, or one this change makes, that the rule above says should have been asked is an `advisory` finding, never `blocking`");
    }

    [Fact]
    public void TheTriageSystemPrompt_JudgesReadinessFromTheIssueAndItsClarificationLogAndReturnsDecisions()
    {
        // Arrange
        string prompt = ReadSystemPrompt(WorkerRole.Triage.Name);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("a person could implement it from the issue and its clarification log"),
            () => prompt.ShouldContain("`decisions`"));
    }

    [Fact]
    public void TheImplementSystemPrompt_RecordsDecisionsInThePullRequestAndOverturnsOnlyWhenRunningCodeShowsThemWrong()
    {
        // Arrange
        string prompt = ReadSystemPrompt(WorkerRole.Implement.Name);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("`notes`"),
            () => prompt.ShouldContain("`attention`"),
            () => prompt.ShouldContain("only when running code shows it wrong"));
    }

    [Fact]
    public void TheTriageSystemPrompt_TagsAManualStepCriterionHumanVerifiedInsteadOfAskingAPerson()
    {
        // Arrange
        string prompt = ReadSystemPrompt(WorkerRole.Triage.Name);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("is tagged human-verified, settled in `decisions` and never asked as a question"),
            () => prompt.ShouldContain("starts with `human-verified:`"),
            () => prompt.ShouldNotContain("waive the criterion"),
            () => prompt.ShouldNotContain("owed after merge"));
    }

    [Fact]
    public void TheTriageSystemPrompt_ListsWhatThePullRequestDescriptionMustRecord()
    {
        // Arrange
        string prompt = ReadSystemPrompt(WorkerRole.Triage.Name);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("`descriptionItems`"),
            () => prompt.ShouldContain("whose claim is about the pull request description, as written or as a decision restates it"),
            () => prompt.ShouldContain("Each criterion a decision marks `human-verified:`, as its unchecked checklist item."),
            () => prompt.ShouldContain("The issue's post-merge steps, as one item naming where the issue lists them."),
            () => prompt.ShouldContain("Leave `descriptionItems` out when nothing applies."),
            () => prompt.ShouldContain("combine related ones"),
            () => prompt.ShouldContain("Do not list screenshots, which the `screenshots` field covers."));
    }

    [Fact]
    public void TheReviewSystemPrompt_AnswersAHumanVerifiedCriterionNotVerifiableFromThePlaceholderAndNeverBlocks()
    {
        // Arrange
        string prompt = ReadSystemPrompt(WorkerRole.Review.Name);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("marks `human-verified:`"),
            () => prompt.ShouldContain("judge it only on whether the review facts' `Pull request description` section has its checklist item"),
            () => prompt.ShouldContain("Always answer it `not_verifiable`"),
            () => prompt.ShouldContain("A missing result for it is never a finding."),
            () => prompt.ShouldContain("A missing placeholder is at most an `advisory` finding, never `blocking`."));
    }

    [Fact]
    public void TheImplementSystemPrompt_PutsAnUncheckedChecklistItemInAttentionForAHumanVerifiedCriterion()
    {
        // Arrange
        string prompt = ReadSystemPrompt(WorkerRole.Implement.Name);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("marks a criterion `human-verified:`"),
            () => prompt.ShouldContain("- [ ] AC<n>: <criterion> — result recorded by a person before merge"));
    }

    private static WorkerRoleCatalogContent LoadRepositoryCatalog() =>
        WorkerRoleCatalogReader.ReadFromDirectory(RepositoryRoot.WorkersDirectory)
            .ShouldBeOfType<Result<WorkerRoleCatalogContent>.Success>().Value;
}
