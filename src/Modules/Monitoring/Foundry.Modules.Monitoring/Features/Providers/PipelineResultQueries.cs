using System.Globalization;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Features.Providers;

/// <summary>
/// Reads a pull request's pipeline for a review or revision run's input (ADR 0143): one listing of every job, then the
/// log tail of at most <see cref="PipelineJobLogResult.MaxExcerptsPerPipeline"/> jobs, failed jobs first and then in
/// pipeline order. A job whose log read fails is listed with its log unreadable; the other jobs are unaffected.
/// </summary>
internal sealed class PipelineResultQueries(
    DbContext dbContext,
    IIssueProviderFactory providerFactory,
    ICredentialResolver credentialResolver,
    ILogger<PipelineResultQueries> logger) : IPipelineResultQueries
{
    // GitLab bounds a job name at 255 characters; the same cap holds a misbehaving server's names and statuses out of
    // the prompt and the stored facts. An over-long URL is dropped rather than cut, since a cut URL is another page.
    private const int MaxFieldLength = 255;
    private const int MaxUrlLength = 2048;

    public async Task<Result<PipelineResults>> GetPipelineResultsAsync(
        MonitoredRepositoryId repositoryId,
        string pullRequestUrl,
        string? headCommit,
        CancellationToken cancellationToken)
    {
        Result<(IIssueProvider Provider, MonitoredRepository Repo)> resolved = await RepositoryProviderResolution.ResolveAsync(
            dbContext, credentialResolver, providerFactory, repositoryId, cancellationToken);

        if (resolved is not Result<(IIssueProvider, MonitoredRepository)>.Success resolvedSuccess)
        {
            return Result<PipelineResults>.Fail(((Result<(IIssueProvider, MonitoredRepository)>.Failure)resolved).Error);
        }

        (IIssueProvider provider, MonitoredRepository repo) = resolvedSuccess.Value;
        Result<ProviderPipeline> listed = await provider.GetPipelineAsync(repo.Slug, pullRequestUrl, headCommit, cancellationToken);

        if (listed is not Result<ProviderPipeline>.Success { Value: { } pipeline })
        {
            return Result<PipelineResults>.Fail(((Result<ProviderPipeline>.Failure)listed).Error);
        }

        if (ValidUrl(pipeline.Url) is not { } pipelineUrl)
        {
            return Result<PipelineResults>.Fail(new Error(
                "Pipeline.InvalidUrl",
                "The provider answered the pipeline with a page that is not an https URL."));
        }

        HashSet<long> excerpted = [.. pipeline.Jobs
            .Where(job => job.Failed)
            .Concat(pipeline.Jobs.Where(job => !job.Failed))
            .Take(PipelineJobLogResult.MaxExcerptsPerPipeline)
            .Select(job => job.Id)];

        List<PipelineJobResult> jobs = [];

        foreach (ProviderPipelineJob job in pipeline.Jobs)
        {
            string name = Sanitize(job.Name);
            string status = Sanitize(job.Status);

            if (name.Length == 0 || status.Length == 0)
            {
                continue;
            }

            PipelineJobLogResult log = excerpted.Contains(job.Id)
                ? await ReadLogAsync(provider, repo.Slug, job.Id, cancellationToken)
                : new PipelineJobLogResult.OmittedByCap();

            jobs.Add(new PipelineJobResult(name, status, ValidUrl(job.Url), log));
        }

        return Result<PipelineResults>.Ok(new PipelineResults(pipelineUrl, pipeline.CommitSha, jobs));
    }

    private async Task<PipelineJobLogResult> ReadLogAsync(
        IIssueProvider provider,
        RepositorySlug slug,
        long jobId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await provider.GetJobLogAsync(slug, jobId, cancellationToken) switch
            {
                Result<CiJobLog.Available>.Success success => new PipelineJobLogResult.Excerpt(success.Value.Text),
                Result<CiJobLog.Available>.Failure failure => Unreadable(slug, jobId, failure.Error.Message),
                _ => throw new InvalidOperationException("Unhandled job log result."),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException
            || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return Unreadable(slug, jobId, ex.GetType().Name);
        }
    }

    private PipelineJobLogResult.Unreadable Unreadable(RepositorySlug slug, long jobId, string reason)
    {
        logger.LogWarning(
            "The log of CI job {JobId} in {Repository} could not be read for a pipeline input; the job is listed without it: {Reason}",
            jobId,
            slug.FullPath,
            reason);
        return new PipelineJobLogResult.Unreadable();
    }

    // Job names are free text a CI file author controls, and they land in a line-oriented prompt table, so each
    // character that breaks or reorders a line becomes a space.
    private static string Sanitize(string text)
    {
        string flattened = new([.. text.Select(character => IsLineBreakingOrInvisible(character) ? ' ' : character)]);
        string trimmed = flattened.Trim();

        if (trimmed.Length <= MaxFieldLength)
        {
            return trimmed;
        }

        string cut = trimmed[..MaxFieldLength];
        return char.IsHighSurrogate(cut[^1]) ? cut[..^1].TrimEnd() : cut.TrimEnd();
    }

    private static string? ValidUrl(string? url) =>
        url is not null
        && url.Length <= MaxUrlLength
        && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && !url.Any(IsLineBreakingOrInvisible)
            ? url
            : null;

    private static bool IsLineBreakingOrInvisible(char character) =>
        char.IsControl(character)
        || char.GetUnicodeCategory(character) is
            UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator
            or UnicodeCategory.Format;
}
