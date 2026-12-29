using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Roles.TriagePromptTests;

public sealed class TriagePrompts
{
    private static readonly string SystemPromptPath =
        Path.Combine(RepositoryRoot.WorkersDirectory, "roles", "triage", "prompts", "system.md");

    [Theory]
    [InlineData("- The change touches auth or crypto, or a persistence schema or data migration.")]
    [InlineData("- It changes who can reach the application: an endpoint opened to anonymous callers, a changed authorization rule, or a new host, port or allowed origin.")]
    [InlineData("- It touches concurrency, transactions, the outbox, idempotency or a state-machine transition.")]
    [InlineData("- It changes a contract with a provider, or a contract that code outside this repository consumes.")]
    [InlineData("- It needs a design with no sibling in the code to copy.")]
    public void TheSystemPrompt_ListsEachDemandTrigger(string trigger)
    {
        // Act
        string text = File.ReadAllText(SystemPromptPath);

        // Assert
        text.ShouldContain(trigger);
    }

    [Fact]
    public void TheSystemPrompt_SaysAnInRepositoryContractIsNoTriggerOnItsOwn()
    {
        // Act
        string text = File.ReadAllText(SystemPromptPath);

        // Assert
        text.ShouldContain("A new or changed endpoint, DTO or module contract is no trigger on its own when every consumer lives in this repository.");
    }

    [Fact]
    public void TheSystemPrompt_TreatsDoubtAboutAnOutsideConsumerAsATrigger()
    {
        // Act
        string text = File.ReadAllText(SystemPromptPath);

        // Assert
        text.ShouldContain("When you cannot tell whether an outside consumer exists, the contract is a trigger.");
    }

    [Fact]
    public void TheSystemPrompt_NoLongerNamesHttpExposure()
    {
        // Act
        string text = File.ReadAllText(SystemPromptPath);

        // Assert
        text.ShouldNotContain("HTTP exposure");
    }
}
