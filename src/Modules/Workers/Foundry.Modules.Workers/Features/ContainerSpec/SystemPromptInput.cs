using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.Modules.Workers.Features.ContainerSpec;

/// <summary>
/// A run's system prompt laid out as an input file on its Hand-off volume (ADR 0138). The entrypoint passes the path to
/// <c>claude --append-system-prompt-file</c>, so no process command line or environment carries the issue text an
/// agent's own <c>ps</c> could match.
/// </summary>
internal static class SystemPromptInput
{
    public const string Directory = "/handoff/in";

    public const string FilePath = "/handoff/in/system-prompt.md";

    // The worker image's node user, which the entrypoint drops to before claude starts; modes as PipelineInput's.
    private const int WorkerUid = 1000;
    private const int DirectoryMode = 0b111_101_101;
    private const int FileMode = 0b110_100_100;

    /// <summary>The <c>/handoff/in</c> directory and the prompt file, in that order, so the directory entry precedes every other input under it.</summary>
    public static IReadOnlyList<ContainerFile> Files(string systemPrompt)
    {
        ArgumentNullException.ThrowIfNull(systemPrompt);

        return
        [
            new ContainerFile.Directory(Directory, WorkerUid, WorkerUid, DirectoryMode),
            new ContainerFile.Regular(FilePath, systemPrompt, WorkerUid, WorkerUid, FileMode),
        ];
    }
}
