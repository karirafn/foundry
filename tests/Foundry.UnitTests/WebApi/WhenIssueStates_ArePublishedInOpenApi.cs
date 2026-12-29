using System.Text.Json.Nodes;

using Foundry.Modules.Issues.Features.StateChanges;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.WebApi;

public sealed class WhenIssueStates_ArePublishedInOpenApi
{
    [Theory]
    [InlineData("IssueSummary")]
    [InlineData("IssueDetail")]
    public void StateEnum_EqualsRegistryNames(string schemaName)
    {
        // Arrange
        JsonNode document = JsonNode.Parse(File.ReadAllText(FindOpenApiPath()))!;

        // Act
        string[] published = document["components"]!["schemas"]![schemaName]!["properties"]!["state"]!["enum"]!
            .AsArray()
            .Select(node => node!.GetValue<string>())
            .ToArray();

        // Assert
        published.ShouldBe(IssueStateRegistry.Active.Concat(IssueStateRegistry.Resolved).Order(StringComparer.Ordinal).ToArray());
    }

    private static string FindOpenApiPath()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string candidate = Path.Combine(directory.FullName, "src", "Foundry.WebApi", "openapi", "v1.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("openapi/v1.json not found above " + AppContext.BaseDirectory);
    }
}
