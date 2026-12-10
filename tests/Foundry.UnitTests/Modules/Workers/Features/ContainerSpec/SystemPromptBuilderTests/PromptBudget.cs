using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Shared.Infrastructure.Docker;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.ContainerSpec.SystemPromptBuilderTests;

public sealed class PromptBudget
{
    [Fact]
    public void TheSystemPromptBudget_StaysBelowTheRuntimesArgStringLimit()
    {
        // Act
        int budget = SystemPromptBuilder.MaxSystemPromptBytes;

        // Assert
        budget.ShouldBeLessThan(IDockerContainerRuntime.MaxArgStringBytes);
    }
}
