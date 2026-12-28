using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.Testing;

public static class WorkerContainerSpecSystemPrompt
{
    /// <summary>The system prompt the spec uploads to the run's Hand-off volume.</summary>
    internal static string SystemPrompt(this WorkerContainerSpec spec) =>
        spec.Files.OfType<ContainerFile.Regular>().Single(file => file.Path == SystemPromptInput.FilePath).Content;
}
