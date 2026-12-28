using System.Text.Json;
using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Features.Roles;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Roles.VerdictSchemaDescriptionTests;

/// <summary>A capped string field's description states its cap, so the model sees the limit before validation rejects it.</summary>
public sealed class VerdictSchemaDescriptions
{
    private static readonly string RolesDirectory =
        Path.Combine(RepositoryRoot.WorkersDirectory, WorkerRoleCatalogReader.RolesFolder);

    [Fact]
    public void EveryDescribedCappedString_NamesItsExactCharacterLimit()
    {
        // Arrange
        string[] files =
        [
            .. Directory.GetFiles(RolesDirectory, "verdict.schema.json", SearchOption.AllDirectories),
            Path.Combine(RolesDirectory, "shared", "verdict.defs.json"),
        ];

        // Act
        List<string> offenders = [];
        foreach (string file in files)
        {
            JsonNode root = JsonNode.Parse(File.ReadAllText(file))!;
            Collect(Path.GetRelativePath(RolesDirectory, file), root, string.Empty, offenders);
        }

        // Assert
        files.Length.ShouldBeGreaterThan(1);
        offenders.ShouldBeEmpty(string.Join('\n', offenders));
    }

    [Fact]
    public void Collect_ADescriptionWithAnotherNumber_IsReportedWithFileAndPath()
    {
        // Arrange
        JsonNode node = JsonNode.Parse(
            """{"properties":{"a":{"type":"string","maxLength":300,"description":"Short, in at most 200 characters."}}}""")!;
        List<string> offenders = [];

        // Act
        Collect("x/verdict.schema.json", node, string.Empty, offenders);

        // Assert
        string offender = offenders.ShouldHaveSingleItem();
        offender.ShouldContain("x/verdict.schema.json");
        offender.ShouldContain("/properties/a");
    }

    private static void Collect(string file, JsonNode? node, string path, List<string> offenders)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj["type"]?.GetValueKind() == JsonValueKind.String
                    && obj["type"]!.GetValue<string>() == "string"
                    && obj["maxLength"]?.GetValueKind() == JsonValueKind.Number
                    && obj["description"]?.GetValueKind() == JsonValueKind.String)
                {
                    int max = obj["maxLength"]!.GetValue<int>();
                    string description = obj["description"]!.GetValue<string>();
                    if (!description.Contains($"at most {max} characters", StringComparison.Ordinal))
                    {
                        offenders.Add($"{file} {path}: description must contain 'at most {max} characters'");
                    }
                }

                foreach (KeyValuePair<string, JsonNode?> child in obj)
                {
                    Collect(file, child.Value, $"{path}/{child.Key}", offenders);
                }

                break;
            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    Collect(file, array[i], $"{path}/{i}", offenders);
                }

                break;
        }
    }
}
