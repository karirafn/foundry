using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Features.Providers;

/// <summary>A pull request's pipeline as a provider lists it: its page, its commit, and every job in pipeline order.</summary>
internal sealed record ProviderPipeline(string Url, string CommitSha, IReadOnlyList<ProviderPipelineJob> Jobs);

/// <summary>
/// One listed CI job: the id <see cref="IIssueProvider.GetJobLogAsync"/> takes, its name, its provider status, its page,
/// and whether that status is a failure.
/// </summary>
internal sealed record ProviderPipelineJob(long Id, string Name, string Status, string? Url, bool Failed);

/// <summary>Provider-neutral errors for <see cref="IIssueProvider.GetPipelineAsync"/>.</summary>
internal static class PipelineErrors
{
    public const string NotSupportedCode = "Pipeline.NotSupported";
    public const string NoPipelineCode = "Pipeline.None";
    public const string OtherCommitCode = "Pipeline.OtherCommit";

    public static Error NotSupported() =>
        new(NotSupportedCode, "This provider does not support reading CI pipelines.");

    public static Error NoPipeline() =>
        new(NoPipelineCode, "The pull request has no pipeline on its head commit.");

    public static Error OtherCommit(string pipelineCommit, string expectedCommit) =>
        new(OtherCommitCode, $"The pull request's head pipeline ran on commit {pipelineCommit}, not on {expectedCommit}.");
}
