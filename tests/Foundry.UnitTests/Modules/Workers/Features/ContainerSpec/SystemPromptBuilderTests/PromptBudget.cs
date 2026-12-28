using Foundry.Modules.Workers.Features.ContainerSpec;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.ContainerSpec.SystemPromptBuilderTests;

public sealed class PromptBudget
{
    [Fact]
    public void TheSystemPromptBudget_Is120000Bytes()
    {
        // Act
        int budget = SystemPromptBuilder.MaxSystemPromptBytes;

        // Assert
        budget.ShouldBe(120_000);
    }
}
