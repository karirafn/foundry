using System.Net;
using System.Text.Json;

using Foundry.Modules.Workers.Features.Roles;
using Foundry.Shared;

using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Workers.Roles.GetWorkerRoleCatalogTests;

public sealed class WhenRequested : IAsyncDisposable
{
    private static readonly Uri Endpoint = new("/api/worker-roles", UriKind.Relative);

    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenRequested()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task BeforeTheImageBuildLoadsTheCatalog_ReturnsServiceUnavailable()
    {
        // Act
        HttpResponseMessage response = await _client.GetAsync(Endpoint, TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("Worker.RoleCatalogNotLoaded");
    }

    [Fact]
    public async Task OnceTheCatalogIsLoaded_ReturnsTheRoleCardsAndPromptSections()
    {
        // Arrange — the image build publishes the catalog; publish one directly.
        WorkerRoleCatalogContent content = WorkerRoleCatalogReader.Parse(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["implement/.claude-plugin/plugin.json"] = """{"name":"implement","description":"Implements an issue."}""",
            ["implement/prompts/system.md"] = "You are implementing issue #{issueNumber}.\n\n{issueContent}",
            ["implement/prompts/task.md"] = "Implement issue #{issueNumber}.",
            ["implement/skills/tdd/SKILL.md"] = "---\nname: tdd\ndescription: Test first.\n---\nBody.",
            ["triage/.claude-plugin/plugin.json"] = """{"name":"triage","description":"Triages an issue."}""",
            ["triage/prompts/system.md"] = "You are triaging issue #{issueNumber}.\n\n{issueContent}",
            ["triage/prompts/task.md"] = "Triage issue #{issueNumber}.",
            ["review/.claude-plugin/plugin.json"] = """{"name":"review","description":"Reviews a pull request."}""",
            ["review/prompts/system.md"] = "You are reviewing issue #{issueNumber}.\n\n{issueContent}",
            ["review/prompts/task.md"] = "Review issue #{issueNumber}.",
            ["postmortem/.claude-plugin/plugin.json"] = """{"name":"postmortem","description":"Diagnoses a finished issue."}""",
            ["postmortem/prompts/system.md"] = "You are diagnosing issue #{issueNumber}.\n\n{issueContent}",
            ["postmortem/prompts/task.md"] = "Diagnose issue #{issueNumber}.",
            ["retrospective/.claude-plugin/plugin.json"] = """{"name":"retrospective","description":"Audits Foundry."}""",
            ["retrospective/prompts/system.md"] = "You are auditing Foundry.",
            ["retrospective/prompts/task.md"] = "Audit Foundry.",
            ["vetting/.claude-plugin/plugin.json"] = """{"name":"vetting","description":"Vets a suggestion."}""",
            ["vetting/prompts/system.md"] = "You are vetting a suggestion.",
            ["vetting/prompts/task.md"] = "Vet the suggestion.",
            ["shared/.claude-plugin/plugin.json"] = """{"name":"shared"}""",
            ["shared/prompts/principles.md"] = "Engineering principles.",
            ["shared/prompts/decisions.md"] = "Ask only about uncertain business logic.",
            ["shared/prompts/principles/testing.md"] = "Testing:",
            ["shared/prompts/principles/design.md"] = "Design:\n- Safe defaults.\n- Typed ids.",
            ["shared/prompts/principles/code.md"] = "Code:",
            ["shared/prompts/principles/domain.md"] = "Domain modelling:",
        }).ShouldBeOfType<Result<WorkerRoleCatalogContent>.Success>().Value;

        _factory.Services.GetRequiredService<IWorkerRoleCatalogStore>().Publish(new WorkerRoleCatalog(
            content,
            new WorkerImageProvenance(
                "foundry-worker:local",
                "sha256:abc",
                new DateTimeOffset(2026, 11, 6, 12, 0, 0, TimeSpan.Zero),
                "71c3f21",
                Verified: true)));

        // Act
        HttpResponseMessage response = await _client.GetAsync(Endpoint, TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        JsonElement root = document.RootElement;
        JsonElement triage = root.GetProperty("roles")[0];
        JsonElement role = root.GetProperty("roles")[1];
        JsonElement review = root.GetProperty("roles")[2];
        JsonElement firstSection = root.GetProperty("promptSections")[0];
        JsonElement principlesSection = root.GetProperty("promptSections")[1];
        root.ShouldSatisfyAllConditions(
            () => root.GetProperty("image").GetProperty("commit").GetString().ShouldBe("71c3f21"),
            () => root.GetProperty("image").GetProperty("verified").GetBoolean().ShouldBeTrue(),
            () => role.GetProperty("name").GetString().ShouldBe("implement"),
            () => role.GetProperty("purpose").GetString().ShouldBe("Implements an issue."),
            () => role.GetProperty("capability").GetString().ShouldBe("full"),
            () => triage.GetProperty("name").GetString().ShouldBe("triage"),
            () => triage.GetProperty("capability").GetString().ShouldBe("restricted"),
            () => role.GetProperty("systemPrompt").GetString().ShouldNotBeNull().ShouldContain("{issueContent}"),
            () => role.GetProperty("skills")[0].GetProperty("description").GetString().ShouldBe("Test first."),
            () => role.GetProperty("verdictSchema").ValueKind.ShouldBe(JsonValueKind.Null),
            () => firstSection.GetProperty("key").GetString().ShouldBe("safety-preamble"),
            () => firstSection.GetProperty("condition").GetString().ShouldBe("Always"),
            () => principlesSection.GetProperty("key").GetString().ShouldBe("principles"),
            () => principlesSection.GetProperty("condition").GetString().ShouldBe("Always"),
            () => principlesSection.GetProperty("content").GetString().ShouldBe("{principles}"),
            () => root.GetProperty("rolePromptSlot").GetString().ShouldBe("{rolePrompt}"),
            () => root.GetProperty("principlesSlot").GetString().ShouldBe("{principles}"),
            () => root.GetProperty("decisionsSlot").GetString().ShouldBe("{decisions}"),
            () => root.GetProperty("promptSections")[2].GetProperty("content").GetString().ShouldBe("{decisions}"),
            () => role.GetProperty("decisionRule").GetString().ShouldBe("Ask only about uncertain business logic."),
            () => triage.GetProperty("decisionRule").GetString().ShouldBe("Ask only about uncertain business logic."),
            () => review.GetProperty("decisionRule").GetString().ShouldBe("Ask only about uncertain business logic."),
            () => Names(root.GetProperty("principleSections")).ShouldBe(["Testing", "Design", "Code", "Domain modelling"]),
            () => Names(role.GetProperty("principleSections")).ShouldBe(["Testing", "Design", "Code", "Domain modelling"]),
            () => role.GetProperty("principles").GetString().ShouldBe(
                "Engineering principles.\n\nTesting:\n\nDesign:\n- [design.1] Safe defaults.\n- [design.2] Typed ids.\n\nCode:\n\nDomain modelling:"),
            () => Names(triage.GetProperty("principleSections")).ShouldBe(["Design", "Domain modelling"]),
            () => triage.GetProperty("principles").GetString().ShouldBe(
                "Engineering principles.\n\nDesign:\n- [design.1] Safe defaults.\n- [design.2] Typed ids.\n\nDomain modelling:"),
            () => review.GetProperty("name").GetString().ShouldBe("review"),
            () => review.GetProperty("capability").GetString().ShouldBe("restricted"),
            () => review.GetProperty("principles").GetString().ShouldBe(role.GetProperty("principles").GetString()));
    }

    private static string[] Names(JsonElement array) =>
        [.. array.EnumerateArray().Select(element => element.GetString().ShouldNotBeNull())];
}
