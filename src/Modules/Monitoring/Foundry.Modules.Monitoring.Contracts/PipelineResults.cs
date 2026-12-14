namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// A pull request's CI pipeline on one commit, read live from the provider (ADR 0143): the pipeline's page, the commit
/// it ran on, and every listed job in pipeline order.
/// </summary>
/// <param name="Url">GitLab: the head pipeline's page. GitHub: the pull request's checks page.</param>
/// <param name="CommitSha">The commit the pipeline ran on.</param>
/// <param name="Jobs">Every job the provider listed, in pipeline order.</param>
public sealed record PipelineResults(string Url, string CommitSha, IReadOnlyList<PipelineJobResult> Jobs);

/// <summary>One CI job: its name, the provider's status for it, its page, and what was read of its log.</summary>
public sealed record PipelineJobResult(string Name, string Status, string? Url, PipelineJobLogResult Log);

/// <summary>What was read of a pipeline job's log.</summary>
public abstract record PipelineJobLogResult
{
    /// <summary>The most job logs read per pipeline, failed jobs first and then in pipeline order.</summary>
    public const int MaxExcerptsPerPipeline = 20;

    private PipelineJobLogResult()
    {
    }

    /// <summary>The log's final bytes, decoded, as the provider returned them.</summary>
    public sealed record Excerpt(string Text) : PipelineJobLogResult;

    /// <summary>Not read, because <see cref="MaxExcerptsPerPipeline"/> other jobs' logs were.</summary>
    public sealed record OmittedByCap : PipelineJobLogResult;

    /// <summary>The provider did not return the log.</summary>
    public sealed record Unreadable : PipelineJobLogResult;
}
